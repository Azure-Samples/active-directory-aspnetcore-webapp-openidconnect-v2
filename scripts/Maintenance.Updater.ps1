Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'Maintenance.Common.ps1')

function Get-MaintenanceUpdatePlan {
    param([string] $RepositoryRoot = (Split-Path $PSScriptRoot -Parent))

    $catalog = Get-MaintenanceCatalog -RepositoryRoot $RepositoryRoot
    $packages = @(foreach ($package in $catalog.packages) {
        $index = Invoke-RestMethod -Uri "https://api.nuget.org/v3-flatcontainer/$($package.ToLowerInvariant())/index.json" -TimeoutSec 30 -MaximumRedirection 0
        $stable = @($index.versions | Where-Object { $_ -is [string] -and $_ -cmatch '^\d+\.\d+\.\d+$' } | Sort-Object { [version] $_ } -Descending)
        if (!$stable.Count) { throw "No stable NuGet version found for $package." }
        $selection = @(Get-MaintenanceSelection -Package $package -TargetVersion $stable[0] -RepositoryRoot $RepositoryRoot)
        [ordered]@{
            package = $package
            targetVersion = $stable[0]
            projects = @($selection | Where-Object status -EQ 'update' | ForEach-Object project)
        }
    })
    [pscustomobject]@{
        packages = $packages
        projects = @($packages | ForEach-Object { $_.projects } | Sort-Object -Unique)
    }
}

function Find-MaintenanceOverlappingPullRequest {
    param(
        [Parameter(Mandatory)][string] $Repository,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]] $Projects
    )

    if (!$Projects.Count) { return }
    $raw = & gh api --paginate --slurp "repos/$Repository/pulls?state=open&base=master&per_page=100"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect open pull requests; refusing publication.' }
    $pages = ($raw -join "`n") | ConvertFrom-Json
    foreach ($page in $pages) {
        foreach ($pr in $page) {
            $raw = & gh api --paginate --slurp "repos/$Repository/pulls/$($pr.number)/files?per_page=100"
            if ($LASTEXITCODE -ne 0) { throw "Cannot inspect files for PR #$($pr.number)." }
            $filePages = ($raw -join "`n") | ConvertFrom-Json
            foreach ($files in $filePages) {
                if (@($files | Where-Object { $_.filename -cin $Projects }).Count) {
                    return $pr.html_url
                }
            }
        }
    }
}

function Assert-MaintenanceCandidateScope {
    param(
        [Parameter(Mandatory)][string] $Baseline,
        [Parameter(Mandatory)][string[]] $Projects
    )

    $head = & git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $head -cne $Baseline) { throw 'The agent must not commit or change the baseline.' }
    $untracked = @(& git ls-files --others --exclude-standard)
    if ($LASTEXITCODE -ne 0 -or $untracked.Count) { throw 'Unexpected untracked files; only edits to existing sample files are allowed.' }
    $changes = @(& git -c core.quotepath=false diff --name-status --no-renames $Baseline)
    if ($LASTEXITCODE -ne 0 -or !$changes.Count) { throw 'No candidate changes to publish.' }
    $directories = @($Projects | ForEach-Object { ($_ -replace '/[^/]+$', '') + '/' } | Sort-Object -Unique)
    foreach ($change in $changes) {
        $status, $path = $change -split "`t", 2
        $inScope = @($directories | Where-Object { $path.StartsWith($_, [StringComparison]::Ordinal) }).Count -gt 0
        if ($status -cne 'M' -or !$inScope -or [IO.Path]::GetExtension($path) -cnotin @('.csproj', '.cs', '.md')) {
            throw "Out-of-scope candidate change: $change"
        }
    }
}
