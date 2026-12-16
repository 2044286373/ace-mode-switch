#requires -Version 7.4
# Release-machine helpers. Only the public certificate identity is used here.
function Get-AceSignTool {
    $path = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\.tools\windows-signing\signtool.exe'))
    if (![IO.File]::Exists($path)) { throw '项目缺少 SignTool。请先运行 share\Get-SigningTools.ps1。' }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne 'A96BF5C2AC6152A7A4BC01B02C85FB6F58A6372EF4D145C951AEB4F49E760430') {
        throw 'SignTool 与项目核准的 SDK 文件不一致。'
    }
    $auth = Get-AuthenticodeSignature -LiteralPath $path
    if ($auth.Status -ne 'Valid' -or $auth.SignatureType -ne 'Authenticode' -or
        $auth.SignerCertificate.GetNameInfo('SimpleName',$false) -cne 'Microsoft Corporation') {
        throw '无法验证微软 SignTool 的发布者。'
    }
    return $path
}

function Test-AceCodeUsage([Security.Cryptography.X509Certificates.X509Certificate2]$Certificate) {
    $eku = $Certificate.Extensions['2.5.29.37']
    if (!$eku) { return $false }
    return $eku.EnhancedKeyUsages.Value -contains '1.3.6.1.5.5.7.3.3'
}

function Get-AceWindowsCert([ValidateSet('CurrentUser','LocalMachine')][string]$Store, [string]$Thumbprint) {
    if ($Thumbprint -notmatch '\A[0-9a-fA-F]{40}\z') { throw '请明确指定 Windows 个人证书库中的 40 位证书指纹。' }
    $path = "Cert:\$Store\My\$Thumbprint"
    if (!(Test-Path -LiteralPath $path)) { throw '所选证书库找不到指定的代码签名证书。未生成任何签名包。' }
    $cert = Get-Item -LiteralPath $path
    $now = Get-Date
    if ($cert.Thumbprint -ine $Thumbprint -or !$cert.HasPrivateKey -or $cert.NotBefore -gt $now -or
        $cert.NotAfter -le $now -or $cert.Subject -eq $cert.Issuer -or !(Test-AceCodeUsage $cert)) {
        throw '证书必须有效、非自签、允许代码签名，且当前账户可访问对应私钥。'
    }
    $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
    try {
        [void]$chain.ChainPolicy.ApplicationPolicy.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
        $chain.ChainPolicy.RevocationMode = 'Online'
        $chain.ChainPolicy.RevocationFlag = 'ExcludeRoot'
        $chain.ChainPolicy.UrlRetrievalTimeout = [TimeSpan]::FromSeconds(20)
        if (!$chain.Build($cert)) { throw '证书链或吊销检查失败。请核对证书和网络连接。' }
    } finally { $chain.Dispose() }
    return $cert
}

function Assert-AceWindowsSignature([string]$Tool,[string]$Path,[string]$Thumbprint) {
    # SignTool /pa uses Authenticode policy. /tw warns about a missing timestamp.
    # Refuse warnings too, and ensure there is actually an embedded signature.
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    $name = [IO.Path]::GetFileName($Path)
    if ($sig.Status -ne 'Valid' -or $sig.SignatureType -ne 'Authenticode' -or
        !$sig.SignerCertificate -or !$sig.TimeStamperCertificate -or
        $sig.SignerCertificate.Subject -eq $sig.SignerCertificate.Issuer -or
        !(Test-AceCodeUsage $sig.SignerCertificate) -or $sig.SignerCertificate.Thumbprint -ine $Thumbprint) {
        throw "$name 的 Windows 签名、证书指纹或时间戳验证失败。"
    }
    & $Tool verify /pa /all /tw /q $Path | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "$name 未通过 Windows Authenticode 策略验证。" }
}

function Invoke-AceWindowsSignature([string]$Tool,[string]$Path,[string]$Thumbprint,
    [ValidateSet('CurrentUser','LocalMachine')][string]$Store,[uri]$TimestampUrl) {
    if (!$TimestampUrl.IsAbsoluteUri -or $TimestampUrl.UserInfo -or $TimestampUrl.Query -or $TimestampUrl.Fragment -or
        ($TimestampUrl.Scheme -ne 'https' -and $TimestampUrl.AbsoluteUri -cne 'http://timestamp.digicert.com/')) {
        throw '请使用不带凭据、查询参数或片段的可信 RFC 3161 时间戳地址。'
    }
    if ((Get-AuthenticodeSignature -LiteralPath $Path).Status -ne 'NotSigned') {
        throw '待签文件已有签名或状态异常，请使用新的编译产物。'
    }
    # /sha1 identifies the exact certificate in My. Both digests use SHA-256.
    $options = @('sign','/s','My','/sha1',$Thumbprint,'/fd','SHA256','/tr',$TimestampUrl.AbsoluteUri,'/td','SHA256')
    if ($Store -eq 'LocalMachine') { $options += '/sm' }
    & $Tool @options $Path | Out-Host
    if ($LASTEXITCODE -ne 0) { throw '签名或时间戳服务未成功完成，已停止打包。' }
    Assert-AceWindowsSignature $Tool $Path $Thumbprint
}
