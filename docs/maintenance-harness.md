# IdWeb Sample Maintenance Harness

This opt-in harness maintains
Azure-Samples/active-directory-aspnetcore-webapp-openidconnect-v2 through
same-repository pull requests targeting master. It is independent of sample
cleanup. Installing it does not change sample dependencies, credentials,
registration scripts, review policies or merge requirements.

## Scope

The catalog in scripts/maintenance-samples.json identifies thirteen eligible
applications, four support UI-test projects and five excluded B2C/sovereign
projects. Excluded files may be absent. Unknown projects or missing retained
projects fail validation rather than silently changing the scope.

Upgrade the six existing direct Microsoft.Identity.Web package families to their
recorded latest stable versions. Preserve newer references and all other packages,
frameworks and configuration. Do not introduce Microsoft.Identity.Client pins:
report its actual transitive resolution separately from the standalone latest.

## Evidence And Compatibility

Trusted Copilot setup runs offline checks, prepares official NuGet version indexes
and package archives, and fetches the exact full IdWeb source commits recorded in
the packages. Tags and release notes are supplementary, not substitutes for those
commits. Original manifests record package/source identities, hashes, project
baselines and source/test comparisons under ignored .maintenance-evidence.

Setup performs a disposable upgraded-build smoke test and restores original sample
bytes. This does not replace validation of the implementer's actual candidate.
The immutable evidence cache is keyed by update branch, the setup catalog hash
and trusted master project blobs. The catalog need not exist on master yet, so
the harness PR can validate before installation. A later upgrade after master changes gets fresh evidence,
even if a branch name is reused; candidate edits alone do not change the key.
Unrelated master commits do not invalidate the project baseline. A missing cache after package edits blocks setup rather
than regenerating evidence at the upgraded version. Immutability checks are not a
security sandbox against an agent with workspace write access; review the diff.

The implementer must invoke the read-only sample-planner before editing. The
planner maps each selected sample's calls to both exact IdWeb revisions and
compares signatures, overloads, parameters, defaults, options, deprecations,
exception types and conditions, error codes, cache behavior and cancellation.
Source-backed required repairs are implemented and revalidated; unsupported
speculative changes are not. External Graph/MSAL and missing runtime coverage
remain explicit DEFER / NOT RUN risks, not proof of compatibility.

Mechanical checks verify provenance, immutable evidence, update scope and builds.
They are not an exhaustive semantic API/exception compatibility analyzer. A
package-only update means no source-backed sample repair was identified, not that
the SDK has no behavioral changes. Live sign-in, Graph, caching and challenge
integration checks need separately approved identities and test procedures.

## Operation

### Manually dispatched updater

The `IdWeb maintenance updater` workflow in
`.github/workflows/maintenance-update.yml` is the entry point for new automated
updates. After merge to master, use Actions > IdWeb maintenance updater > Run
workflow. No schedule is enabled. It runs only in the upstream
repository on master. No personal token or cloud-agent task is used.

An organization administrator must enable **Allow use of Copilot CLI billed to
the organization**. The candidate job uses read-only repository access plus
`copilot-requests: write`. Only the separate non-AI publication job receives a
GitHub App installation token for branch pushes and PR creation; it does not
depend on allowing `GITHUB_TOKEN` to create PRs. The CLI is installed from the current
`@github/copilot` release to support organization-billed token authentication.

Install `id4s-sample-maintenance-automation` on this repository with contents write,
pull requests write and metadata read permissions. Configure the repository (or
an organization variable/secret explicitly available to this repository):

- Actions variable `MAINTENANCE_APP_CLIENT_ID`: `Iv23lifsOgAF8deJrFXQ`.
- Actions secret `MAINTENANCE_APP_PRIVATE_KEY`: the full PEM private-key contents,
  including the BEGIN/END lines. Never commit or upload the PEM as a repository file.

The pinned `actions/create-github-app-token` action requests only contents and
pull-request write access, scoped to this repository, and revokes its installation
token when the job finishes. The private key and token are not passed to the AI
candidate job or included in its artifact. Missing credentials or an unavailable
installation fail publication; there is no personal-token or `GITHUB_TOKEN`
publication fallback. The publisher's `GITHUB_TOKEN` has contents read and Actions
write permissions only, for checkout and explicit CI dispatch/observation.

Discovery checks all six cataloged package feeds and never downgrades. No newer
references means no implementation or PR. As a conservative duplicate/conflict
guard, any open PR targeting master that touches an affected project file skips
the update, even if its title or target version differs. This is checked again
before publication. The workflow serializes its own runs; a simultaneous external
publisher can still race the final check. Feed/API failures stop, not no-op.

The existing evidence fetcher prepares pristine original evidence before the
implementer/planner runs. SDK source evidence stays in RUNNER_TEMP outside the
sample checkout so the recursive sample solution glob cannot build SDK evidence.
Workflow-candidate mode allows only modifications to
existing C#, Markdown and project files inside outdated project directories.
No new files, harness/configuration changes, commits or publication by the agent
are accepted. Missing evidence, blocked planning or any failed check stops the
workflow without a PR. These guards are not a sandbox against malicious sample
code; only trusted master is an entry point and the AI job has no write token.

The workflow reruns offline harness suites, original-manifest validation with all
retained-project builds, and the solution build before exporting a candidate.
The separate publication job checks for overlap and unchanged master, applies
only that candidate, pushes it and opens the PR with the changes already present.
It does not use the autonomy marker or start the legacy repair controller.

The publisher retains explicit dispatch of `.NET` and `Maintenance validation`
against the new branch and waits for each exact-head result, using `GITHUB_TOKEN`
in a separate step rather than granting the App Actions permissions. App-authenticated
publication can also trigger normal push/PR workflows; explicit dispatch is retained
as an independent validation gate and may result in additional runs.
It does not rerun or repair
failures, approve anything, or merge. Live Azure tests remain a separate Azure
Pipelines PR integration; verify that integration and protected-resource access
for bot-created PRs independently. This workflow does not claim live tests ran.

### Legacy cloud-agent review/repair controller

After merge, a maintainer starts a sample-implementer cloud task in this repository
against master. AGENTS.md defines its planner, original-evidence, candidate-build,
metadata and same-PR repair contract. Keep its description concise and retain
the opt-in marker `<!-- maintenance-autonomy:v1 -->`.

For every independent manual update, start a fresh branch from current master.
Setup discovers the latest stable versions again and captures the versions now
in those projects, not the baseline or target from an earlier upgrade. If all
references are current, do not create an empty PR. A later stable release can be
selected on the next invocation without changing the harness. Only repairs of
the same update reuse its branch and immutable evidence; a release published
during those repairs belongs to a subsequent update. No scheduler is required.

An administrator must separately enable native Copilot automatic review for draft
PRs and new pushes targeting master. No policy is installed or changed by this
branch. A native COMMENTED review is not approval, and no open inline findings do
not establish complete authentication compatibility or permission to merge.

Start one trusted controller per opted-in PR, using an existing supported GitHub
CLI user login with verified upstream write access:

```powershell
node .github/scripts/maintenance-review-loop.cjs PR_NUMBER --check
node .github/scripts/maintenance-review-loop.cjs PR_NUMBER --watch
```

The controller reads trusted master code, not PR code, and observes native PR and
agent-session events. It restricts work to opted-in same-repository copilot/
branches targeting master. It never approves workflows or merges PRs. It strips
only GitHub's generated description suffix after the agent finishes, preserving
the agent-written evidence and opt-in marker. It posts no redundant status comments.

Completed failed CI may rerun failed jobs up to three total attempts per workflow
run (initial attempt plus two retries), using GitHub's persisted run_attempt.
Approval gates and cancellation stop automation. Remaining failures and native
review findings enter a separate maximum of three agent repair cycles per PR.
Durable head/cycle markers and fresh-head checks prevent resetting the repair
budget or dispatching stale requests. Agent replies require source/check evidence
and exact-head disposition markers; replies do not resolve threads automatically.

Cancelling an agent task bound to the PR stops CI retries, repair requests and
description cleanup, even if the task pushed a new head before cancellation.
New tasks or controller restarts alone do not authorize resuming. To resume, the
verified maintainer user running the controller must explicitly post a PR comment
containing only `<!-- maintenance-resume:v1 task=TASK_ID -->`, using the newest
cancelled PR task's exact ID, after that task's cancellation. Then restart the
controller. Missing task ordering or cancellation timestamps fail closed. An
untrusted comment, an older authorization or another PR's task cannot resume work;
a subsequent cancellation requires fresh authorization. Repair budgets are unchanged.

The optional maintenance-review-loop.yml workflow is manual-only and checks out
master. Before dispatching it, configure an approved GitHub App user-to-server
credential as MAINTENANCE_AGENT_USER_TOKEN for a maintainer with repository write
access. GitHub agent initiation does not support GITHUB_TOKEN or App installation
tokens. Do not add a PAT or copy a local login into Actions secrets. No credential,
schedule, initial-task automation or production activation is supplied here.

## Validation

Run the safe mocked suites locally with PowerShell 7 and Node.js:

```powershell
pwsh -NoProfile -File ./scripts/Test-Maintenance.ps1
pwsh -NoProfile -File ./scripts/Test-MaintenanceRelease.ps1
pwsh -NoProfile -File ./scripts/Test-MaintenanceUpdater.ps1
node --test .github/scripts/maintenance-review-loop.test.cjs
```

They use synthetic fixtures and mocked network/build calls; they do not fetch
real packages, run SDK tests or authenticate users. Only an approved hosted
environment may run the actual candidate validation:

```powershell
./scripts/Validate-Maintenance.ps1 -CoordinatedManifest $env:MAINTENANCE_COORDINATED_MANIFEST -Build
```

maintenance-validation.yml runs the offline suites and all thirteen retained
application builds on master pushes and PRs. Existing solution workflows remain
unchanged. Human execution approval follows existing policy; human merge approval
is separate. No auto-merge is enabled.

Fork testing demonstrated a version-only update, original-manifest candidate
builds, green CI, native exact-head review and a controller REVIEWED result. That
review still flagged runtime compatibility gaps. No live CI failure or actionable
inline finding occurred, so retry dispatch, agent repair continuation and resumed
evidence-cache restoration remain mock-tested or unexercised, not proven end to end.