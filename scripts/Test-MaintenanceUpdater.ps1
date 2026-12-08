$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Maintenance.Updater.ps1')

function Assert-Updater {
    param([bool] $Condition, [string] $Message)
    if (!$Condition) { throw $Message }
}
function Assert-UpdaterFailure {
    param([scriptblock] $Action)
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    Assert-Updater $failed 'Expected updater to fail closed.'
}

$catalog = Get-MaintenanceCatalog
$root = Split-Path $PSScriptRoot -Parent
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('idweb-updater-' + [guid]::NewGuid())
$state = @{ calls = 0; target = '99.0.0'; apiFailure = $false; file = $catalog.projects[0] }
function Invoke-RestMethod {
    param($Uri, $TimeoutSec, $MaximumRedirection)
    if ($Uri -notmatch '^https://api\.nuget\.org/v3-flatcontainer/microsoft\.identity\.web[^/]*/index\.json$' -or
        $TimeoutSec -ne 30 -or $MaximumRedirection -ne 0) { throw 'Unexpected network request.' }
    $state.calls++
    @{ versions = @('0.0.1', $state.target, '100.0.0-preview.1') }
}
function gh {
    $global:LASTEXITCODE = if ($state.apiFailure) { 1 } else { 0 }
    if ($state.apiFailure) { return }
    if ($args[-1] -like '*/files?*') {
        return ConvertTo-Json -InputObject @(@(@{ filename = 'README.md' }), @(@{ filename = $state.file })) -Depth 5 -Compress
    }
    return ConvertTo-Json -InputObject @(@(@{ number = 1; html_url = 'https://github.com/example/repo/pull/1' })) -Depth 5 -Compress
}

try {
    New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts') -Force | Out-Null
    Copy-Item (Join-Path $PSScriptRoot 'maintenance-samples.json') (Join-Path $fixture 'scripts/maintenance-samples.json')
    foreach ($path in @($catalog.projects) + @($catalog.supportProjects)) {
        $destination = Join-Path $fixture $path
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        Copy-Item (Join-Path $root $path) $destination
        if ($path -cin $catalog.projects) {
            [xml] $project = Get-Content $destination -Raw
            foreach ($reference in $project.SelectNodes('//PackageReference')) {
                if ($reference.Include -cin $catalog.packages) { $reference.SetAttribute('Version', '99.0.0') }
            }
            $project.Save($destination)
        }
    }
    git init --quiet $fixture
    if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize fixture.' }
    git -C $fixture add .
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stage fixture.' }
    git -C $fixture -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet -m fixture
    if ($LASTEXITCODE -ne 0) { throw 'Cannot commit fixture.' }

    $plan = Get-MaintenanceUpdatePlan -RepositoryRoot $fixture
    Assert-Updater (!$plan.projects.Count -and $state.calls -eq $catalog.packages.Count) 'All six current package families must be a no-op.'
    $state.target = '0.0.1'
    $plan = Get-MaintenanceUpdatePlan -RepositoryRoot $fixture
    Assert-Updater (!$plan.projects.Count) 'Newer project references must never be downgraded.'
    $state.target = '99.1.0'
    $plan = Get-MaintenanceUpdatePlan -RepositoryRoot $fixture
    Assert-Updater ($plan.projects.Count -eq $catalog.projects.Count) 'A later stable release must select all affected projects.'
    Assert-Updater (@($plan.packages | Where-Object targetVersion -CNE '99.1.0').Count -eq 0) 'Prerelease versions must not be selected.'

    $existing = Find-MaintenanceOverlappingPullRequest -Repository example/repo -Projects $plan.projects
    Assert-Updater ($existing -ceq 'https://github.com/example/repo/pull/1') 'Overlapping PR on a later file page must prevent a duplicate.'
    $state.file = 'unrelated/Other.csproj'
    Assert-Updater (!(Find-MaintenanceOverlappingPullRequest -Repository example/repo -Projects $plan.projects)) 'Unrelated PR must not block an update.'
    $state.apiFailure = $true
    Assert-UpdaterFailure { Find-MaintenanceOverlappingPullRequest -Repository example/repo -Projects $plan.projects }
    $state.apiFailure = $false

    Push-Location $fixture
    try {
        $baseline = git rev-parse HEAD
        $selected = $catalog.projects[0]
        Add-Content -LiteralPath $selected -Value '<!-- candidate -->'
        Assert-MaintenanceCandidateScope -Baseline $baseline -Projects @($selected)
        Add-Content -LiteralPath scripts/maintenance-samples.json -Value ' '
        Assert-UpdaterFailure { Assert-MaintenanceCandidateScope -Baseline $baseline -Projects @($selected) }
        Assert-UpdaterFailure { Assert-MaintenanceCandidateScope -Baseline ('0' * 40) -Projects @($selected) }
    } finally { Pop-Location }
    'PASS: offline updater no-op, stable discovery, duplicate/API failure and publication-scope checks.'
} finally {
    if (Test-Path -LiteralPath $fixture) { Remove-Item -LiteralPath $fixture -Recurse -Force }
}
