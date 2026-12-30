# Signs files with a code signing certificate of this user, chosen by its thumbprint. Used by build-installer.ps1 and by Inno Setup.
param(
    [Parameter(Mandatory = $true)]
    [string]$CertificateThumbprint,

    [Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)]
    [string[]]$Files
)

$ErrorActionPreference = "Stop"
$certificate = Get-Item "Cert:\CurrentUser\My\$CertificateThumbprint"
foreach ($file in $Files) {
    # The time stamp keeps the signature valid after the certificate has expired.
    $signature = Set-AuthenticodeSignature -LiteralPath $file -Certificate $certificate -HashAlgorithm SHA256 -IncludeChain NotRoot -TimestampServer "http://timestamp.digicert.com"
    if ($signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint) {
        throw "$file could not be signed: $($signature.StatusMessage)"
    }
}
