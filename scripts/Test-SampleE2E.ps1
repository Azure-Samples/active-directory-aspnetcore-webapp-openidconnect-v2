[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SampleE2E.Common.ps1')
function Assert-Rejected {
    param([scriptblock] $Action)
    $rejected = $false
    try { & $Action } catch { $rejected = $true }
    if (!$rejected) { throw 'Expected invalid E2E configuration/results to be rejected.' }
}

$settings = @{
    E2E_ALLOW_LIVE = 'true'
    E2E_TENANT_ID = '11111111-1111-1111-1111-111111111111'
    E2E_CLIENT_ID = '22222222-2222-2222-2222-222222222222'
    E2E_CERTIFICATE_THUMBPRINT = 'A' * 40
    E2E_AUTH_PFX_BASE64 = 'synthetic-only'
    E2E_USER_NAME = 'synthetic@example.invalid'
    E2E_USER_PASSWORD = 'not-a-real-password'
}
Assert-SampleE2ESettings -Values $settings
$missing = $settings.Clone()
$missing.Remove('E2E_USER_PASSWORD')
Assert-Rejected { Assert-SampleE2ESettings -Values $missing }
$disabled = $settings.Clone()
$disabled.E2E_ALLOW_LIVE = 'false'
Assert-Rejected { Assert-SampleE2ESettings -Values $disabled }
$unresolved = $settings.Clone()
$unresolved.E2E_AUTH_PFX_BASE64 = '$(IdentitySamples-Test-Auth)'
Assert-Rejected { Assert-SampleE2ESettings -Values $unresolved }
$invalid = $settings.Clone()
$invalid.E2E_CLIENT_ID = [guid]::Empty.ToString()
Assert-Rejected { Assert-SampleE2ESettings -Values $invalid }

$path = Join-Path ([IO.Path]::GetTempPath()) ("sample-e2e-results-" + [guid]::NewGuid() + '.trx')
try {
    Assert-Rejected { Assert-SampleE2EResult -Path $path }
    foreach ($counters in @(
        'total="0" executed="0" passed="0" failed="0"',
        'total="2" executed="1" passed="1" failed="0"',
        'total="2" executed="2" passed="1" failed="1"',
        'total="1" executed="1" passed="1" failed="0"'
    )) {
        [IO.File]::WriteAllText($path, "<TestRun><ResultSummary><Counters $counters /></ResultSummary></TestRun>")
        Assert-Rejected { Assert-SampleE2EResult -Path $path }
    }
    [IO.File]::WriteAllText($path, '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><ResultSummary><Counters total="2" executed="2" passed="2" failed="0" /></ResultSummary></TestRun>')
    Assert-SampleE2EResult -Path $path
} finally {
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
}
Write-Host 'PASS: offline E2E configuration and missing/skipped/failed-result checks. No cloud calls or sign-in performed.'
