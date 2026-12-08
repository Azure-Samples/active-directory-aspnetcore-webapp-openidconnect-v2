[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $ResultsDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:TF_BUILD -ne 'True') { throw 'Sample builds and functional execution require an approved hosted Azure Pipelines agent.' }
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'UiTests\SampleFunctionalTests\SampleFunctionalTests.csproj'
$cases = @(
    @{ Name = 'API_MYORG'; Project = '4-WebApp-your-API\4-1-MyOrg\TodoListService\TodoListService.csproj'; Count = 5 },
    @{ Name = 'API_ANYORG'; Project = '4-WebApp-your-API\4-3-AnyOrg\TodoListService\ToDoListService.csproj'; Count = 6 },
    @{ Name = 'CLIENT_MYORG'; Project = '4-WebApp-your-API\4-1-MyOrg\Client\TodoListClient.csproj'; Count = 2 },
    @{ Name = 'CLIENT_ANYORG'; Project = '4-WebApp-your-API\4-3-AnyOrg\ToDoListClient\ToDoListClient.csproj'; Count = 2 },
    @{ Name = 'ROLES'; Project = '5-WebApp-AuthZ\5-1-Roles\WebApp-OpenIDConnect-DotNet.csproj'; Count = 3 },
    @{ Name = 'GROUPS'; Project = '5-WebApp-AuthZ\5-2-Groups\WebApp-OpenIDConnect-DotNet.csproj'; Count = 4 },
    @{ Name = 'MULTI_API'; Project = '3-WebApp-multi-APIs\WebApp-OpenIDConnect-DotNet.csproj'; Count = 2 },
    @{ Name = 'HYBRID'; Project = '2-WebApp-graph-user\2-5-HybridFlow\2-5-HybridFlow.csproj'; Count = 2 },
    @{ Name = 'BFF'; Project = '2-WebApp-graph-user\2-6-BFF-Proxy\CallGraphBFF.csproj'; Count = 4 }
)
New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
$failed = @()
foreach ($case in $cases) {
    $result = Join-Path $ResultsDirectory ($case.Name + '.trx')
    if (Test-Path -LiteralPath $result) { throw 'Functional results require a fresh directory.' }
    $sampleProject = [IO.Path]::GetRelativePath((Split-Path $project -Parent), (Join-Path $root $case.Project))
    Write-Host "Running mocked functional coverage: $($case.Name). No lab credentials are used."
    & dotnet test $project --configuration Release --framework net8.0 "-p:SampleScenario=$($case.Name)" "-p:SampleProject=$sampleProject" --logger "trx;LogFileName=$($case.Name).trx" --results-directory $ResultsDirectory -- RunConfiguration.TreatNoTestsAsError=true
    if ($LASTEXITCODE -ne 0) { $failed += $case.Name; continue }
    if (!(Test-Path -LiteralPath $result -PathType Leaf)) { $failed += $case.Name; continue }
    [xml] $trx = Get-Content -LiteralPath $result -Raw
    $counters = $trx.SelectSingleNode('/*[local-name()="TestRun"]/*[local-name()="ResultSummary"]/*[local-name()="Counters"]')
    $expected = [string]$case.Count
    if ($null -eq $counters -or $counters.GetAttribute('total') -cne $expected -or
        $counters.GetAttribute('executed') -cne $expected -or $counters.GetAttribute('passed') -cne $expected -or
        $counters.GetAttribute('failed') -cne '0') { $failed += $case.Name }
}
if ($failed.Count) { throw "Functional sample checks failed or returned incomplete results: $($failed -join ', ')." }
Write-Host 'PASS: 30 mocked functional tests across nine additional sample projects. This is not live Entra, SQL, external-IdP, ARM/Storage, SPA-browser or OBO validation.'
