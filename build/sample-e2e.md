# Sample validation pipeline

`azure-pipelines-sample-e2e.yml` builds and exercises the existing samples on
disposable Windows Azure Pipelines agents. It is independent of the maintenance
automation in PR #833: it does not dispatch an agent, post repair comments, rerun
failed jobs or change package versions. A failed check leaves the run failed.

## Coverage

| Checks | Required results |
| --- | --- |
| Mocked functional checks across nine sample applications | 29 |
| Synthetic sign-in browser regressions (no lab credentials) | 8 |
| Live certificate-backed cases across eleven sample projects | 10 |

The functional tests use synthetic identities and mocked external HTTP boundaries.
The live cases cover OIDC sign-in, a Graph profile, both Todo client/API CRUD flows
(including AnyOrg OBO), role and group authorization, multi-API Graph profile,
hybrid server profile and BFF authentication/profile. SQL-dependent scenarios,
cross-tenant onboarding, ARM/Blob calls, external identity providers and SPA-only
browser behavior are **not covered**.

Missing, skipped, incomplete or failed live results fail the run. `runLiveTests`
defaults to `true`. A manually queued build-only run may set it to `false`; that
run explicitly reports live tests as **NOT RUN**, not as passing live validation.
Functional cases continue collecting results after an individual failure and then
fail the job; no case is automatically retried.

## Azure DevOps configuration

Create a pipeline in the upstream Azure DevOps project using this YAML and the
upstream GitHub repository. The YAML enables PR validation, including drafts.
Creating a GitHub PR alone does not register an Azure DevOps pipeline.

Configure these non-secret pipeline variables in Azure DevOps. YAML parameters
default to the corresponding variable references, so automatic PR builds use the
same configuration without per-PR YAML edits.

| Pipeline variable | Value |
| --- | --- |
| `SampleE2EAzureServiceConnection` | Approved Key Vault read service connection |
| `SampleE2EKeyVaultName` | Dedicated test Key Vault name |
| `SampleE2ETenantId` | Isolated test tenant ID |
| `SampleE2EClientId` | Shared web-app registration ID |
| `SampleE2EApiClientId` | Separate API registration ID |
| `SampleE2EAdminGroupId` | Dedicated admin security-group ID |
| `SampleE2EMemberGroupId` | Different member security-group ID |
| `SampleE2ECertificateThumbprint` | Registered authentication certificate thumbprint |

Restrict configuration changes to trusted maintainers. Authorize only this
pipeline to use the service connection and the `IdentitySamples-SampleE2E`
environment. Configure resource checks and GitHub fork-build settings **before**
enabling PR builds: external-fork/untrusted code must not execute with lab
credentials. Disabling secret variables for fork builds alone is not sufficient,
because an authorized Key Vault task retrieves secrets through a service connection.
Do not grant all pipelines access or automatically approve protected-resource checks.

The live job reads only these Key Vault secrets:

- `IdentitySamples-Test-Auth`: base64 PFX with a private key and empty PFX password.
- `IdentitySamples-Test-UserName`: dedicated test-user name.
- `IdentitySamples-Test-UserPassword`: dedicated test-user password.

The web registration needs the selected sample callback paths on
`https://localhost:44321`, a matching public authentication certificate, delegated
Graph/API permissions and preapproved consent. The API registration needs the
Todo scopes and the matching certificate where required for OBO. Assign the test
user the sample app role and isolated security groups, with the expected directory
read permissions. The test user must satisfy the approved sign-in policy; the
runner does not bypass consent, MFA, federation or security-registration prompts.
Tenant resources and credentials are configured separately, not provisioned by
this pipeline or stored in the repository.

The live runner uses the build artifact from the same run, checks required
assemblies, imports the dedicated certificate, temporarily trusts a generated
localhost HTTPS certificate and removes both afterward. Browser screenshots,
traces, page contents and raw application output are withheld; TRX results contain
allowlisted diagnostics and are published without attachments.

## Validation and failures

Post-password sign-in waits for recognized browser states within one 60-second
deadline instead of sleeping between page checks. Only the recognized Entra
"Stay signed in?" prompt may be declined, once; a generic "No" button is never
enough. The BFF account check waits until the OIDC callback finishes before
navigating. Consent, additional verification, password rejection and incomplete
callbacks produce allowlisted diagnostics without page text or tokens. These
checks do not disable tenant policy, grant consent or retry failed sign-ins.

The `BrowserRegression` tests exercise this handling with synthetic pages and
intercept every browser request. They need Chromium but no tenant, credentials,
certificate trust changes or running sample applications. Run them with
`dotnet test UiTests/SignInSmokeTests/SignInSmokeTests.csproj --filter Category=BrowserRegression`.
They are separate from the ten required live cases and do not prove live sign-in.

The tests check sample behavior: authentication, HTTP outcomes, authorization and
returned application data. Exact diagnostic-message assertions are not included.
Sample builds and functional/live execution belong
on the approved disposable hosted agents. Runtime credential-origin protection,
configuration/result validation and secret-safe diagnostics remain enabled.

Inspect the failing task and published per-sample test results when CI fails.
An incomplete Entra callback alone does not prove a package regression. Stop for
maintainer investigation; do not silently retry, weaken assertions, change tenant
policy or dispatch an automatic repair.

This port deliberately does not change application code. In particular, the
fork's separate AnyOrg `Startup.cs` Graph scope-binding fix is not included.
The new tests exercise the upstream implementation as it is and may expose
existing defects; any application fix belongs in a separate reviewed change.

The only PR #833 harness integration is registering the two new test projects in
the existing support-project catalog and updating its inventory regression check.
They are not added to the thirteen applications selected for dependency updates.
The existing manual review-loop workflow is unchanged and is not invoked by this
pipeline; leave it undispatched for a stop-on-failure update-and-test process.
