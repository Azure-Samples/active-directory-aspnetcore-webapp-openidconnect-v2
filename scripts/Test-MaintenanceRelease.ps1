$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Maintenance.Common.ps1')
$references = @(Get-MaintenanceSelection -Package 'Microsoft.Identity.Web.UI' -TargetVersion '0.0.1')
$highestVersion = [version] ($references.originalVersion | Sort-Object { [version] $_ } -Descending | Select-Object -First 1)
$nextMajor = $highestVersion.Major + 1
$targetVersion = "$nextMajor.10.0"
$state = @{ versions = @("$nextMajor.8.2", $targetVersion, "$($nextMajor + 1).0.0-preview.1"); calls = 0 }
function Invoke-RestMethod {
    param($Uri, $TimeoutSec, $MaximumRedirection)
    if ($Uri -cne 'https://api.nuget.org/v3-flatcontainer/microsoft.identity.web.ui/index.json' -or
        $TimeoutSec -ne 30 -or $MaximumRedirection -ne 0) { throw 'Unexpected network request.' }
    $state.calls++
    @{ versions = $state.versions }
}
function Assert-Release {
    param([bool] $Condition, [string] $Message)
    if (!$Condition) { throw $Message }
}
function Assert-ReleaseFailure {
    param([scriptblock] $Action)
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    Assert-Release $failed 'Expected discovery to fail closed.'
}
$result = & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1')
Assert-Release ($result.version -ceq $targetVersion) 'Stable versions must sort numerically and exclude prereleases.'
Assert-Release ($result.updateAvailable -and $result.projects.Count -eq $references.Count) 'Outdated retained projects were not selected.'
Assert-Release ($result.releaseUrl -ceq "https://github.com/AzureAD/microsoft-identity-web/releases/tag/$targetVersion") 'Unexpected release URL.'
Assert-Release (@($result.projects | Where-Object { $_ -match 'B2C|Sovereign|UiTests' }).Count -eq 0) 'Excluded/support projects selected.'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('idweb-future-release-' + [guid]::NewGuid())
try {
    $catalog = Get-MaintenanceCatalog
    $root = Split-Path $PSScriptRoot -Parent
    New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'maintenance-samples.json') -Destination (Join-Path $fixture 'scripts/maintenance-samples.json')
    foreach ($path in @($catalog.projects) + @($catalog.supportProjects)) {
        $destination = Join-Path $fixture $path
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $root $path) -Destination $destination
        if ($path -in $catalog.projects) {
            [xml] $project = Get-Content -LiteralPath $destination -Raw
            foreach ($reference in $project.SelectNodes('//PackageReference[@Include="Microsoft.Identity.Web.UI"]')) { $reference.SetAttribute('Version', $targetVersion) }
            $project.Save($destination)
        }
    }
    & git init --quiet $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize successive-release fixture.' }
    & git -C $fixture add .
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stage successive-release fixture.' }
    $result = & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1') -RepositoryRoot $fixture
    Assert-Release (!$result.updateAvailable -and $result.projects.Count -eq 0) 'An already-upgraded baseline must not produce another update for the same latest version.'
    $futureVersion = "$($nextMajor + 1).0.0"
    $state.versions = @($targetVersion, $futureVersion, "$($nextMajor + 2).0.0-preview.1")
    $result = & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1') -RepositoryRoot $fixture
    Assert-Release ($result.updateAvailable -and $result.version -ceq $futureVersion -and $result.projects.Count -eq $references.Count) 'A later invocation must discover the new latest release from the upgraded baseline.'
    $futureSelection = @(Get-MaintenanceSelection -Package Microsoft.Identity.Web.UI -TargetVersion $futureVersion -RepositoryRoot $fixture)
    Assert-Release (@($futureSelection | Where-Object { $_.originalVersion -cne $targetVersion -or $_.status -ne 'update' }).Count -eq 0) 'Future discovery reused the historical baseline.'
    'PASS: already-upgraded samples are a no-op until a later stable release becomes available.'
} finally {
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
$state.versions = @('0.0.1')
$result = & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1')
Assert-Release (!$result.updateAvailable -and $result.projects.Count -eq 0) 'Discovery must never downgrade projects.'
$state.versions = @('99.0.0-preview', 'invalid')
Assert-ReleaseFailure { & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1') }
$previousCalls = $state.calls
Assert-ReleaseFailure { & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1') -Package 'Microsoft.Identity.Client' }
Assert-Release ($state.calls -eq $previousCalls) 'Unapproved packages must fail before network access.'
$state.versions = @($targetVersion)
function Invoke-RestMethod { throw 'Simulated feed failure' }
Assert-ReleaseFailure { & (Join-Path $PSScriptRoot 'Find-MaintenanceRelease.ps1') }
'PASS: offline release discovery checks (mocked feed only).'