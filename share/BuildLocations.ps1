#requires -Version 7.4
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$cache = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\.tools\dtf-4.0.6'))
$bin = Join-Path $cache 'bin'
[void][IO.Directory]::CreateDirectory($bin)
$packages = @{
    'wixtoolset.dtf.customaction' = 'C68E10871B61A3775B0DA578DAC030F822A62058D32152382C070BED25560786'
    'wixtoolset.dtf.windowsinstaller' = 'BF013D52F9386FAB124F0CAF227FD70768B3EB15F93267DE43BEB36B21F95AF6'
}
foreach ($name in $packages.Keys) {
    $file = "$name.4.0.6.nupkg"
    $path = Join-Path $cache $file
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$name/4.0.6/$file" -OutFile $path
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $packages[$name]) { throw "Bad NuGet digest: $name" }
    $archive = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName -cmatch '^(tools/(x64/SfxCA\.dll|WixToolset\.Dtf\.(MakeSfxCA\.exe(\.config)?|(Compression(\.Cab)?|Resources)\.dll))|lib/net20/WixToolset\.Dtf\.WindowsInstaller\.dll)$') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $bin $entry.Name),$true)
            }
        }
    } finally { $archive.Dispose() }
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $inputFiles = 'LocationDialog.cs','LocationRules.cs','Locations.cs','SetupResult.cs','CustomAction.config','BuildLocations.ps1'
    $stamp = 'SelectFolders.sha256'
    $output = Join-Path $PSScriptRoot 'SelectFolders.CA.dll'
    $hashes = @((Get-FileHash -LiteralPath $inputFiles).Hash)
    if ((Test-Path -LiteralPath $output) -and (Test-Path -LiteralPath $stamp) -and
        (Get-Content -LiteralPath $stamp -Raw).Trim() -ceq (($hashes + (Get-FileHash -LiteralPath $output).Hash) -join ',')) { return }
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $dtf = Join-Path $bin 'WixToolset.Dtf.WindowsInstaller.dll'
    $assembly = Join-Path $bin 'SelectFolders.dll'
    & $compiler /nologo /target:library /platform:x64 /optimize+ /warnaserror+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$dtf" "/out:$assembly" LocationDialog.cs LocationRules.cs Locations.cs SetupResult.cs
    if ($LASTEXITCODE) { throw 'Installer dialog build failed' }
    & "$bin\WixToolset.Dtf.MakeSfxCA.exe" $output "$bin\SfxCA.dll" $assembly $dtf "$PSScriptRoot\CustomAction.config"
    if ($LASTEXITCODE) { throw 'Could not package the installer dialog.' }
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot $stamp),(($hashes + (Get-FileHash -LiteralPath $output).Hash) -join ','))
} finally { Pop-Location }
