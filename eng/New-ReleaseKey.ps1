#Requires -Version 7.5
# Run once on a trusted workstation. Never commit the PFX or print its contents.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Path, [switch]$TestKey)
$ErrorActionPreference = 'Stop'
function New-ZancellCertificate([string]$Name) {
    $rsa = [Security.Cryptography.RSA]::Create(3072)
    try {
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            "CN=$Name", $rsa, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $usages = [Security.Cryptography.OidCollection]::new()
        [void]$usages.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $true))
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true))
        $now = [DateTimeOffset]::UtcNow
        return $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddYears(5))
    } finally { $rsa.Dispose() }
}

$file = [IO.Path]::GetFullPath($Path)
if ([IO.Path]::GetExtension($file) -ne '.pfx' -or (Test-Path -LiteralPath "$file.pub")) {
    throw 'Specify a fresh .pfx file in a private directory'
}
$name = if ($TestKey) { 'Zancell Test' } else { 'Zancell' }
$certificate = New-ZancellCertificate $name
try {
    $stream = [IO.File]::Open($file, 'CreateNew', 'Write', 'None')
    try { $stream.Write($certificate.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx)) }
    finally { $stream.Dispose() }
    [IO.File]::WriteAllText("$file.pub", [Convert]::ToBase64String($certificate.PublicKey.ExportSubjectPublicKeyInfo()))
} finally { $certificate.Dispose() }
Write-Output "Keep $file private. The public update key is in $file.pub."
