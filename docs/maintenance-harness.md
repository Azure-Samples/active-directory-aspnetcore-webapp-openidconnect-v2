# IdWeb Sample Maintenance Harness

This opt-in harness maintains
Azure-Samples/active-directory-aspnetcore-webapp-openidconnect-v2 through
same-repository pull requests targeting master. It is independent of sample
cleanup. Installing it does not change sample dependencies, credentials,
registration scripts, review policies or merge requirements.

## Scope

The catalog in scripts/maintenance-samples.json identifies thirteen eligible
applications, five support UI-test projects and five excluded B2C/sovereign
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

### Manual Azure DevOps E2E Pilot

The branch-only pipeline in `build/azure-pipelines-sample-e2e.yml` is separate
from maintenance builds. It has no push/PR triggers and opens no PR. The initial
pilot builds `1-WebApp-OIDC/1-1-MyOrg`, `2-WebApp-graph-user/2-1-Call-MSGraph`
and `UiTests/SignInSmokeTests`, validates the required published assemblies
(including the Graph project's explicit `CallMSGraph.dll` output), runs offline
checks, and publishes non-secret binaries. Artifact checks run before any lab
credentials are retrieved. It does not claim coverage of the other eleven applications.

In IdentityDivision / IDDP, create a pipeline using the existing GitHub repository,
select the pilot branch and **Existing Azure Pipelines YAML file**, and select the
path above. Save/queue it against that branch with `runLiveTests=false` first.
No new Azure Repos repository or merged PR is necessary. A successful offline run
is not a successful live sign-in.

If the branch is hosted in an existing GitHub fork because upstream access is
read-only, select that fork as the Azure DevOps source and authorize its GitHub
connection. A pipeline pointed at upstream cannot select a fork-only branch.
The YAML and scripts remain suitable for the upstream repository after review.

Before any credentialed run, an administrator must create and protect the
`IdentitySamples-SampleE2E` Azure DevOps environment and the dedicated federated
Azure service connection. Authorize only the pilot pipeline, not all pipelines,
and restrict environment/service-connection administration to trusted maintainers.
The pilot's dedicated per-run approval check was removed at the maintainer's
request; a queued live run proceeds automatically after a successful build.
This does not enable push/PR triggers or remove organizational requirements.
Use only reviewed source revisions; pipeline-only authorization does not make
arbitrary branch contents trusted. Untrusted PR code must never execute with these credentials.
Do not enable fork triggers or bypass existing organizational requirements.

Provisioning is an explicitly authorized administrator operation, not a pipeline
runtime permission. Use the new
`IdentitySamples-Test-WebClient` registration, not existing MSAL applications:

- Register `https://localhost:44321/signin-oidc` as a **Web** redirect and upload
  the dedicated `IdentitySamples-Test-Auth` public certificate.
- Pre-consent the sign-in scopes requested by the sample for the lab user/tenant
  so that first use does not stop at an interactive consent prompt. The runtime
  pipeline identity must not have directory provisioning or consent privileges.
- Grant the pipeline identity access only to the dedicated test vault. The
  `AzureKeyVault@2` task needs secret Get/List access; fetching the certificate's
  backing secret/PFX requires secret access, not just public certificate access.
  Use the dedicated vault's narrowly scoped RBAC rather than subscription-wide
  access. Permit the hosted agent through the approved vault networking policy.
- Store `IdentitySamples-Test-Auth` as the Key Vault certificate's base64 PFX
  backing secret (empty export password), plus `IdentitySamples-Test-UserName`
  and `IdentitySamples-Test-UserPassword` secrets.
- Use a dedicated cloud-only lab user whose approved policy supports unattended
  browser sign-in. This test never grants consent or bypasses MFA, Conditional
  Access, federation, CAPTCHA or expired-password prompts. Resolve such
  prerequisites administratively; do not weaken tenant-wide policies.

Queue the same branch with `runLiveTests=true` and supply `azureServiceConnection`,
`keyVaultName`, `tenantId`, `clientId`, and the certificate's 40-character
`certificateThumbprint`. These parameters are non-secret. Never place passwords,
PFX contents or private keys in YAML, parameters, appsettings, commits or artifacts.

The protected stage installs the matching Playwright Chromium browser, imports
the validated authentication certificate into CurrentUser/My, and creates a
separate temporary localhost HTTPS certificate trusted only on the disposable
Microsoft-hosted Windows agent. The agent must be elevated: only the localhost
public certificate is trusted in LocalMachine/Root, avoiding the interactive
Windows confirmation for CurrentUser/Root. HTTPS validation remains enabled.
Sanitized phase messages identify certificate-setup stalls without logging secrets.
It runs two real anonymous-challenge / certificate-backed code-redemption
tests: the basic MyOrg page and the Graph sample's `/Home/Profile` page. The Graph
test checks the returned user principal name and a valid object ID, rather than
treating an HTTP 200 or the login page as Graph success. No mailbox/license is
required for these two tests. It removes its certificates and temporary HTTPS PFX in
a finally block; use disposable agents because forced job termination can
interrupt cleanup. The test stops only its own sample process.

No sample settings or package versions are rewritten. User credentials are not
passed to the sample process. Test output contains no browser traces, screenshots,
page HTML, raw application logs or Playwright exception details. Authentication
failures report only a fixed classification or an AADSTS error code, not the
surrounding page text or credentials. TRX publication
disables attachments, and the runner requires exactly two executed, passing live
test. Missing configuration, zero discovered tests, skipped tests or failed
sign-in cannot produce a live success. This pilot does not test Graph contacts,
sign-out, SQL persistence, cross-tenant sign-in, authorization roles/groups or the
other sample scenarios. Extend coverage before calling the full catalog validated.

Offline runner checks require only PowerShell 7:

```powershell
pwsh -NoProfile -File .\scripts\Test-SampleE2E.ps1
```

The pipeline also builds the new test project and runs its `Category=Offline`
credential-origin guard tests. Live tests must run only on the approved hosted
agent, after protected-resource approval.

The lab user retains the tenant's normal sign-in/password policies; no MFA or
Conditional Access exclusions are created. Rotate the test password before its
vault-secret expiration and the certificate before its expiry, updating both
application public keys and the queued thumbprint when rotating the certificate.
The authentication certificate's private key must not be copied to the repository.

Run the safe mocked suites locally with PowerShell 7 and Node.js:

```powershell
pwsh -NoProfile -File ./scripts/Test-Maintenance.ps1
pwsh -NoProfile -File ./scripts/Test-MaintenanceRelease.ps1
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