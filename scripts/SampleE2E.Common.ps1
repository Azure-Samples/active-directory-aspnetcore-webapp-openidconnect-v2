Set-StrictMode -Version Latest

function Assert-SampleE2ESettings {
    param([System.Collections.IDictionary] $Values = [Environment]::GetEnvironmentVariables())

    foreach ($name in @('E2E_ALLOW_LIVE', 'E2E_TENANT_ID', 'E2E_CLIENT_ID', 'E2E_API_CLIENT_ID', 'E2E_ADMIN_GROUP_ID', 'E2E_MEMBER_GROUP_ID', 'E2E_CERTIFICATE_THUMBPRINT', 'E2E_AUTH_PFX_BASE64', 'E2E_USER_NAME', 'E2E_USER_PASSWORD')) {
        $value = [string]$Values[$name]
        if ([string]::IsNullOrWhiteSpace($value) -or $value.StartsWith('$(')) { throw "Required setting $name is missing or unresolved." }
    }
    if ($Values['E2E_ALLOW_LIVE'] -cne 'true') { throw 'Live sign-in requires explicit E2E_ALLOW_LIVE=true.' }
    foreach ($name in @('E2E_TENANT_ID', 'E2E_CLIENT_ID', 'E2E_API_CLIENT_ID', 'E2E_ADMIN_GROUP_ID', 'E2E_MEMBER_GROUP_ID')) {
        $id = [guid]::Empty
        if (![guid]::TryParse([string]$Values[$name], [ref]$id) -or $id -eq [guid]::Empty) { throw "$name must be a non-empty GUID." }
    }
    if ($Values['E2E_CLIENT_ID'] -eq $Values['E2E_API_CLIENT_ID'] -or $Values['E2E_ADMIN_GROUP_ID'] -eq $Values['E2E_MEMBER_GROUP_ID']) {
        throw 'Client/API registrations and admin/member authorization groups must be distinct.'
    }
    if ($Values['E2E_CERTIFICATE_THUMBPRINT'] -notmatch '^[A-Fa-f0-9]{40}$') { throw 'E2E_CERTIFICATE_THUMBPRINT must be a SHA-1 certificate thumbprint.' }
}

function Assert-SampleE2EResult {
    param([Parameter(Mandatory)][string] $Path)

    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'The required live TRX result is missing.' }
    [xml] $result = Get-Content -LiteralPath $Path -Raw
    $counters = $result.SelectSingleNode('/*[local-name()="TestRun"]/*[local-name()="ResultSummary"]/*[local-name()="Counters"]')
    if ($null -eq $counters -or $counters.GetAttribute('total') -cne '10' -or
        $counters.GetAttribute('executed') -cne '10' -or $counters.GetAttribute('passed') -cne '10' -or
        $counters.GetAttribute('failed') -cne '0') {
        throw 'Live validation requires exactly ten executed and passing tests; missing, skipped or failed tests are not success.'
    }
}
