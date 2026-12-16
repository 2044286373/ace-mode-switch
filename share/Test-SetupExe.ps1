#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Msi
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-SetupInput([string]$Path, [string]$Extension) {
    $item = Get-Item -LiteralPath $Path
    if ($item -isnot [IO.FileInfo] -or $item.Extension -ine $Extension -or
        $item.Name -like 'TEST-ONLY-*' -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular release $Extension file."
    }
    return $item.FullName
}

function Read-MsiColumn($Database, [string]$Query) {
    $view = $Database.GetType().InvokeMember('OpenView','InvokeMethod',$null,$Database,@($Query))
    try {
        [void]$view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null)
        while ($null -ne ($record = $view.GetType().InvokeMember('Fetch','InvokeMethod',$null,$view,$null))) {
            try { [string]$record.GetType().InvokeMember('StringData','GetProperty',$null,$record,@(1)) }
            finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record) }
        }
    } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
}

function Read-ReleaseVersion([string]$Path) {
    $installer = $database = $summary = $null
    try {
        $installer = New-Object -ComObject WindowsInstaller.Installer
        # MSIDBOPEN_READONLY. No installer session or custom action is started.
        $database = $installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@($Path,0))
        $summary = $database.GetType().InvokeMember('SummaryInformation','GetProperty',$null,$database,@(0))
        $platform = $summary.GetType().InvokeMember('Property','GetProperty',$null,$summary,@(7))
        $family = Read-MsiColumn $database "SELECT Value FROM Property WHERE Property='UpgradeCode'"
        if ($platform -cne 'x64;2052' -or $family -ine '{D233BB31-FF60-4704-84DD-BE4F4FC63878}') {
            throw 'Expected an x64 ACE Mode Switch MSI.'
        }
        $conditions = @(Read-MsiColumn $database 'SELECT `Condition` FROM `LaunchCondition`')
        if ($conditions -match '^\s*1\s*=\s*0\s*$') { throw 'Test-only MSI is blocked.' }
        $version = Read-MsiColumn $database "SELECT Value FROM Property WHERE Property='ProductVersion'"
        if ($version -cnotmatch '^\d+\.\d+\.\d+$' -or ([version]$version).ToString(3) -cne $version) {
            throw 'Expected a three-part MSI ProductVersion.'
        }
        return $version
    } finally {
        foreach ($obj in $summary,$database,$installer) {
            if ($null -ne $obj) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($obj) }
        }
    }
}

$exePath = Get-SetupInput $Setup '.exe'
$msiPath = Get-SetupInput $Msi '.msi'
$setupStream = $msiStream = $pe = $null
try {
    $msiStream = [IO.File]::OpenRead($msiPath)
    $setupStream = [IO.File]::OpenRead($exePath)
    if ($msiStream.Length -lt 1 -or $msiStream.Length -gt 32MB) { throw 'Invalid MSI size for the update feed.' }
    $version = Read-ReleaseVersion $msiPath
    $pe = [Reflection.PortableExecutable.PEReader]::new($setupStream,[Reflection.PortableExecutable.PEStreamOptions]::LeaveOpen)
    $headers = $pe.PEHeaders
    if (!$pe.HasMetadata -or $headers.CoffHeader.Machine -ne [Reflection.PortableExecutable.Machine]::Amd64 -or
        $headers.PEHeader.Magic -ne [Reflection.PortableExecutable.PEMagic]::PE32Plus -or
        $headers.PEHeader.Subsystem -ne [Reflection.PortableExecutable.Subsystem]::WindowsGui -or
        $headers.IsDll -or !$headers.IsExe) {
        throw 'Expected a managed AMD64 Windows GUI executable.'
    }
    # Read only native resources, excluding the embedded managed MSI payload.
    $native = $headers.PEHeader.ResourceTableDirectory
    $nativeBytes = $pe.GetSectionData($native.RelativeVirtualAddress).GetReader(0,$native.Size).ReadBytes($native.Size)
    $manifest = [Text.Encoding]::UTF8.GetString($nativeBytes)
    if ($manifest -cnotmatch '<requestedExecutionLevel\s+level="requireAdministrator"\s+uiAccess="false"\s*/>') {
        throw 'The setup launcher must request Windows administrator approval.'
    }
    # Inspect the manifest directly. Never load the assembly or run its entry point.
    $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    if (!$metadata.IsAssembly -or $metadata.GetAssemblyDefinition().Version.ToString() -cne "$version.0" -or
        [Diagnostics.FileVersionInfo]::GetVersionInfo($exePath).FileVersion -cne "$version.0") {
        throw "Setup assembly and file versions must both be $version.0."
    }
    if ($metadata.ManifestResources.Count -ne 1) { throw 'Expected exactly one manifest resource.' }
    foreach ($handle in $metadata.ManifestResources) {
        $resource = $metadata.GetManifestResource($handle)
        if (!$resource.Implementation.IsNil -or $metadata.GetString($resource.Name) -cne 'Setup.msi') {
            throw 'Expected a single embedded Setup.msi resource.'
        }
        $directory = $headers.CorHeader.ResourcesDirectory
        if ($resource.Offset -lt 0 -or $resource.Offset -gt $directory.Size - 4) { throw 'Invalid resource offset.' }
        $section = $pe.GetSectionData($directory.RelativeVirtualAddress)
        $reader = $section.GetReader([int]$resource.Offset, $directory.Size - [int]$resource.Offset)
        $length = $reader.ReadInt32()
        if ($length -ne $msiStream.Length -or $length -gt $reader.RemainingBytes) { throw 'Wrong embedded MSI length.' }
        $payload = $reader.ReadBytes($length)
        $original = [byte[]]::new($length)
        $msiStream.ReadExactly($original, 0, $length)
        if (![Linq.Enumerable]::SequenceEqual[byte]($payload,$original)) { throw 'Embedded MSI differs from the release MSI.' }
    }
    $setupStream.Position = 0
    [pscustomobject]@{
        Version   = $version
        Bytes     = $setupStream.Length
        SHA256    = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($setupStream))
        MsiBytes  = $msiStream.Length
        MsiSHA256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($original))
    }
} finally {
    if ($null -ne $pe) { $pe.Dispose() }
    if ($null -ne $setupStream) { $setupStream.Dispose() }
    if ($null -ne $msiStream) { $msiStream.Dispose() }
}
