#requires -Version 7.4
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'WindowsSigning.ps1')
$dir = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\.tools\windows-signing'))
$tool = Join-Path $dir 'signtool.exe'
if (![IO.File]::Exists($tool)) {
    [void][IO.Directory]::CreateDirectory($dir)
    $package = 'microsoft.windows.sdk.buildtools.10.0.28000.3231.nupkg'
    $archive = Join-Path $dir $package
    if (![IO.File]::Exists($archive)) {
        $uri = "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/10.0.28000.3231/$package"
        Invoke-WebRequest -Uri $uri -OutFile $archive -MaximumRedirection 0 -TimeoutSec 120
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -cne '8A4264AE5B6294FBE74718F954FE276A5EE88C0DF2B2483A6E5F53CE2BE963D0') {
        throw 'Windows SDK 工具包校验失败。'
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $entry = $zip.GetEntry('bin/10.0.28000.0/x64/signtool.exe')
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$tool,$false)
    } finally { $zip.Dispose() }
}
Get-AceSignTool
