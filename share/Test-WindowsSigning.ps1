#requires -Version 7.4
# Local verification only. No certificate-store changes, no timestamp submission and no deployment.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'WindowsSigning.ps1')
$root = Split-Path -Parent $PSScriptRoot
$tool = Get-AceSignTool
$reference = Get-AuthenticodeSignature -LiteralPath $tool
Assert-AceWindowsSignature $tool $tool $reference.SignerCertificate.Thumbprint
'PASS Microsoft Authenticode signature, timestamp and pinned tool hash'

function Confirm-AceRefusal([scriptblock]$Action,[string]$Pattern) {
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -notmatch $Pattern) { throw }
        return
    }
    throw 'Unexpected success for a negative test.'
}
$missing = '0' * 40
Confirm-AceRefusal { & (Join-Path $PSScriptRoot 'New-WindowsSignedMsi.ps1') -Thumbprint $missing } '找不到指定'
Confirm-AceRefusal { Assert-AceWindowsSignature $tool $tool $missing } '签名、证书指纹或时间戳'
Confirm-AceRefusal { Assert-AceWindowsSignature $tool (Join-Path $root 'AceModeSwitch.exe') $missing } '签名、证书指纹或时间戳'
'PASS missing certificate, mismatched publisher and unsigned release rejected'

# Temporary, untrusted test identity for a blocked test MSI only. The private key stays in memory.
$lab = (New-Item -ItemType Directory -Path (Join-Path $root ('qa-sign-' + [guid]::NewGuid().ToString('N')))).FullName
$cer = Join-Path $lab 'qa-public.cer'
$testPackage = Join-Path $lab 'TEST-ONLY-unsigned-trust.msi'
$key = [Security.Cryptography.RSA]::Create(2048)
$cert = $null
function Add-AceTestSignature([string]$Path) {
    if ([IO.Path]::GetDirectoryName($Path) -ne $lab) { throw 'Expected an isolated file.' }
    & $tool sign /q /fd SHA256 /f $cer /dg $lab $Path | Out-Null
    if ($LASTEXITCODE) { throw 'Test digest generation failed.' }
    $digest = [Convert]::FromBase64String([IO.File]::ReadAllText("$Path.dig"))
    $signed = $key.SignHash($digest,'SHA256',[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllText("$Path.dig.signed",[Convert]::ToBase64String($signed),[Text.Encoding]::ASCII)
    & $tool sign /q /di $lab $Path | Out-Null
    if ($LASTEXITCODE) { throw 'Test signature embedding failed.' }
    $result = Get-AuthenticodeSignature -LiteralPath $Path
    if ($result.SignatureType -ne 'Authenticode' -or !$result.SignerCertificate -or
        $result.SignerCertificate.Thumbprint -ne $cert.Thumbprint -or $result.Status -eq 'Valid') {
        throw 'Expected an embedded but untrusted test signature.'
    }
    Confirm-AceRefusal { Assert-AceWindowsSignature $tool $Path $cert.Thumbprint } '签名、证书指纹或时间戳'
}
try {
    $req = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=ACE packaging test only - untrusted',$key,'SHA256',[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $usage = [Security.Cryptography.OidCollection]::new()
    [void]$usage.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    $req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usage,$false))
    $cert = $req.CreateSelfSigned([DateTimeOffset]::Now.AddMinutes(-1),[DateTimeOffset]::Now.AddMinutes(15))
    [IO.File]::WriteAllBytes($cer,$cert.RawData)
    foreach ($name in 'AceModeSwitch.exe','ModeLogin.exe','AceSwitch.ico') {
        $copy = Join-Path $lab $name
        [IO.File]::Copy((Join-Path $root $name),$copy,$false)
        if ($name.EndsWith('.exe')) { Add-AceTestSignature $copy }
    }
    & (Join-Path $PSScriptRoot 'BuildMsi.ps1') -TestOnly -Source $lab -Output $testPackage | Out-Null
    Add-AceTestSignature $testPackage
    & (Join-Path $PSScriptRoot 'Validate.ps1') -TestOnly -Source $lab -Msi $testPackage | Out-Null
    & (Join-Path $PSScriptRoot 'Probe.ps1') -TestOnly -Msi $testPackage | Out-Null
    'PASS two signed EXE copies, blocked test MSI, embedded signatures and exact payload hashes'
    $out = Join-Path $lab 'never-produced'
    Confirm-AceRefusal {
        & (Join-Path $PSScriptRoot 'New-Feed.ps1') -Msi $testPackage -Destination $out -Notes 'QA' -WindowsThumbprint $cert.Thumbprint
    } '签名、证书指纹或时间戳'
    Confirm-AceRefusal {
        & (Join-Path $PSScriptRoot 'New-Feed.ps1') -Msi $testPackage -Destination $out -Notes 'QA'
    } '存在已签名文件或签名状态异常'
    if (Test-Path -LiteralPath $out) { throw 'Rejected test package created a release folder.' }
    'PASS untrusted signatures rejected in both modes before creating any feed file'
} finally {
    if ($cert) { $cert.Dispose() }
    $key.Dispose()
}
