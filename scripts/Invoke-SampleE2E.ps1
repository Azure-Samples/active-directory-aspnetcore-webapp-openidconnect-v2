[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ArtifactDirectory,
    [Parameter(Mandatory)][string] $ResultsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SampleE2E.Common.ps1')
Assert-SampleE2ESettings
if (!$IsWindows -or $env:TF_BUILD -ne 'True') { throw 'Live execution is restricted to an approved disposable Windows Azure Pipelines agent.' }

$testAssembly = Join-Path $ArtifactDirectory 'tests\SignInSmokeTests.dll'
$sampleRoot = Join-Path $ArtifactDirectory 'sample'
foreach ($path in @($testAssembly, (Join-Path $sampleRoot 'oidc\WebApp-OpenIDConnect-DotNet.dll'), (Join-Path $sampleRoot 'graph\WebApp-OpenIDConnect-DotNet-graph.dll'))) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw 'The published sample/test artifact is missing.' }
}
New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
$resultPath = Join-Path $ResultsDirectory 'live.trx'
if (Test-Path -LiteralPath $resultPath) { throw 'Results must use a fresh directory; an earlier TRX cannot validate this run.' }

$thumbprint = $env:E2E_CERTIFICATE_THUMBPRINT.ToUpperInvariant()
$store = [System.Security.Cryptography.X509Certificates.X509Store]::new('My', 'CurrentUser')
$roots = [System.Security.Cryptography.X509Certificates.X509Store]::new('Root', 'CurrentUser')
$authCertificate = $null
$httpsCertificate = $null
$rsa = $null
$httpsPath = Join-Path $env:AGENT_TEMPDIRECTORY ("sample-e2e-https-" + [guid]::NewGuid() + '.pfx')
$authAdded = $false
$rootAdded = $false
$bytes = $null
try {
    $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    $roots.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    if (@($store.Certificates | Where-Object Thumbprint -EQ $thumbprint).Count) { throw 'The test certificate already exists on this agent; use a fresh disposable agent.' }
    try { $bytes = [Convert]::FromBase64String($env:E2E_AUTH_PFX_BASE64) }
    catch [FormatException] { throw 'The certificate secret must contain a base64-encoded PFX.' }
    $env:E2E_AUTH_PFX_BASE64 = $null
    $inspection = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
        $bytes, [string]::Empty, [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
    try {
        if (!$inspection.HasPrivateKey -or $inspection.Thumbprint -cne $thumbprint -or
            $inspection.NotBefore.ToUniversalTime() -gt [datetime]::UtcNow -or
            $inspection.NotAfter.ToUniversalTime() -le [datetime]::UtcNow) {
            throw 'The certificate must have a private key, match the configured thumbprint and be currently valid.'
        }
    } finally { $inspection.Dispose() }
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::UserKeySet -bor
        [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]::PersistKeySet
    $authCertificate = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($bytes, [string]::Empty, $flags)
    $store.Add($authCertificate)
    $authAdded = $true
    [Array]::Clear($bytes, 0, $bytes.Length)

    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=localhost', $rsa, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $san = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $san.AddDnsName('localhost')
    $request.CertificateExtensions.Add($san.Build())
    $usages = [System.Security.Cryptography.OidCollection]::new()
    $usages.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1')) | Out-Null
    $request.CertificateExtensions.Add([System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($usages, $true))
    $httpsCertificate = $request.CreateSelfSigned([datetimeoffset]::UtcNow.AddMinutes(-5), [datetimeoffset]::UtcNow.AddDays(1))
    $httpsPassword = [Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    Write-Host "##vso[task.setsecret]$httpsPassword"
    [IO.File]::WriteAllBytes($httpsPath, $httpsCertificate.Export(
        [System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $httpsPassword))
    $roots.Add($httpsCertificate)
    $rootAdded = $true

    $env:E2E_SAMPLE_ROOT = $sampleRoot
    $env:E2E_HTTPS_PFX_PATH = $httpsPath
    $env:E2E_HTTPS_PFX_PASSWORD = $httpsPassword
    & dotnet test $testAssembly --filter 'Category=Live' --logger 'trx;LogFileName=live.trx' --results-directory $ResultsDirectory -- RunConfiguration.TreatNoTestsAsError=true
    if ($LASTEXITCODE -ne 0) { throw 'A live sample test failed. See the sanitized test-stage failure in Azure DevOps.' }
    Assert-SampleE2EResult -Path $resultPath
    Write-Host 'PASS: two real certificate-backed sample tests: MyOrg sign-in and Microsoft Graph profile. SQL persistence and other scenarios: NOT RUN.'
} finally {
    if ($null -ne $bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
    $env:E2E_AUTH_PFX_BASE64 = $null
    $env:E2E_USER_PASSWORD = $null
    $env:E2E_HTTPS_PFX_PASSWORD = $null
    try {
        if ($rootAdded) { $roots.Remove($httpsCertificate) }
    } finally {
        try {
            if ($authAdded) { Remove-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint" -DeleteKey -Force }
        } finally {
            try {
                if (Test-Path -LiteralPath $httpsPath) { Remove-Item -LiteralPath $httpsPath -Force }
            } finally {
                if ($null -ne $authCertificate) { $authCertificate.Dispose() }
                if ($null -ne $httpsCertificate) { $httpsCertificate.Dispose() }
                if ($null -ne $rsa) { $rsa.Dispose() }
                $roots.Dispose()
                $store.Dispose()
            }
        }
    }
}
