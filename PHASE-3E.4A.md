# Phase 3E.4A — Dependency security remediation

## Baseline
Master: def588fe9ba49562b6990056cd404808a7967361.
Phase 3E.4 was locally verified: 17/17 real SQL Server integration tests
passed; 347 total, 346 passed, zero failed, one expected manual OCR skip.
Existing application functionality retained. No real AI requests made.

## Findings: user-supplied package audit and dependency graphs

- System.Text.Json 11.0.0: high-severity GHSA-jhxf-6qff-p2jg
  (CVE-2026-128145) and GHSA-mr7c-36pq-2g89 (CVE-2026-136570).
  The advisories identify 11.0.1 and 10.0.16 as fixed releases in their
  respective version families. The source dependency in Infrastructure
  is Microsoft.Extensions.Hosting 11.0.0 via Configuration.Json,
  Configuration.UserSecrets -> Configuration.Json, Logging.Console
  and Logging.EventSource.
- Microsoft.Build.Tasks.Git 10.0.102: moderate-severity
  GHSA-23fw-v26w-5fgq (CVE-2026-62900). Fixed 10.0.111 in the 10.0.1xx
  package family. Introduced in Infrastructure by OpenAI 2.9.0 ->
  Microsoft.SourceLink.GitHub 10.0.102 -> Microsoft.Build.Tasks.Git
  10.0.102. Web and Tests inherit both paths from Infrastructure.
- Installed Microsoft.NETCore.App, Microsoft.AspNetCore.App and
  Microsoft.WindowsDesktop.App 10.0.16 meet the cited JSON advisory
  minimum for .NET 10. The installed shared runtime does not fix a
  separately referenced vulnerable NuGet package. Installed SDK(s)
  were not listed; check the active SDK separately.

## Change set

| Project | Direct package | Old -> new |
| --- | --- | --- |
| Application | Microsoft.Extensions.Options | 11.0.0 -> 11.0.1 |
| Infrastructure | Microsoft.Extensions.Hosting | 11.0.0 -> 11.0.1 |
| Infrastructure | OpenAI | 2.9.0 -> 2.9.1 |

Hosting 11.0.1's published dependencies include the 11.0.1 JSON and
logging-related Extensions packages; Configuration.Json and
Logging.Console 11.0.1 require System.Text.Json >=11.0.1 for net10.0.
Align Options in Application with the hosting family. OpenAI 2.9.1's
published net10.0 dependency list is System.ClientModel >=1.9.0, with
no Microsoft.SourceLink.GitHub dependency. This is the minimal SDK
patch-level upgrade to remove the observed SourceLink dependency path;
do not add redundant build tooling references unless evidence requires
it. No claim that these are the newest possible packages or that every
security issue is eliminated. Verify the actual resolved graph locally.

No new migration, UI change, business logic or test changes. Target
framework remains net10.0, EF Core packages and CLI remain 10.0.15,
OCR and PDF packages unchanged, AI disabled by default.

## Apply and verify

Use a clean working tree and place the downloaded patch outside the repo.

    git switch master
    git pull --ff-only
    git rev-parse --short HEAD
    git status --short
    git apply --check "$HOME\Downloads\InsuranceAnalyzer_Phase3E.4A.patch"
    git apply "$HOME\Downloads\InsuranceAnalyzer_Phase3E.4A.patch"
    git diff --check

Expected baseline def588f. No Add-Migration or Update-Database.

    dotnet restore InsuranceAnalyzer.slnx
    dotnet list InsuranceAnalyzer.slnx package --vulnerable --include-transitive
    dotnet nuget why InsuranceAnalyzer.slnx System.Text.Json
    dotnet nuget why InsuranceAnalyzer.slnx Microsoft.Build.Tasks.Git
    dotnet --info
    dotnet build InsuranceAnalyzer.slnx --no-restore

Expected: no reported vulnerable packages, System.Text.Json 11.0.1
or later patched version on all affected paths, original Git/SourceLink
chain removed. If Git package remains by a different path, inspect the
graph and ensure the selected version is patched; do not blindly pin or
suppress advisories. Stop on restore errors, package downgrade, warnings
or changed audit findings and share relevant output.

The .NET SDK can also include SourceLink build tooling independent of
NuGet references. Microsoft's build advisory lists fixed 10.0 SDKs
10.0.111 and 10.0.303, with the 10.0.2xx feature band out of servicing.
Use a currently serviced, patched SDK/Visual Studio installation;
installed runtime output alone does not confirm SDK patching. Update
through trusted Microsoft distribution if needed. Do not change target
framework or remove older runtimes for other applications as part of
this patch.

Re-run Phase 3E.4 synthetic SQL integration tests with the local,
process-scoped INSURANCEANALYZER_SQL_TEST_CONNECTION opt-in exactly as
documented in PHASE-3E.4.md, keeping credentials out of files and chat.
In the same PowerShell session:

    dotnet test InsuranceAnalyzer.slnx --no-build --filter "Category=SqlServerIntegration"
    dotnet test InsuranceAnalyzer.slnx --no-build
    Remove-Item Env:INSURANCEANALYZER_SQL_TEST_CONNECTION -ErrorAction SilentlyContinue

Expected: 17 integration cases passed, 347 full-suite cases (346 passed,
0 failed, 1 expected manual OCR skip). Without opt-in, 329 pass and 18
skip. Verify temporary DB cleanup with the existing prefix query and
exercise old policy/document create/view/upload/parse/download/delete
flows with AI disabled. Do not call the real external provider.

Patch was source/XML reviewed and checked for forward/reverse application.
No SDK or SQL Server was available in the patch-generation environment;
restore, build, audit and tests have not been executed here. No commit
or push performed. Close Phase 3E after locally verified clean audit,
integration/regression results and review of residual risks.
CR-06 and durable filesystem/SQL crash reconciliation remain deferred.

Recommended commit:

    Phase 3E.4A: Remediate vulnerable transitive NuGet dependencies

## References

- https://github.com/advisories/GHSA-jhxf-6qff-p2jg
- https://github.com/advisories/GHSA-mr7c-36pq-2g89
- https://github.com/advisories/GHSA-23fw-v26w-5fgq
- https://www.nuget.org/packages/Microsoft.Extensions.Hosting/11.0.1
- https://www.nuget.org/packages/Microsoft.Extensions.Configuration.Json/11.0.1
- https://www.nuget.org/packages/Microsoft.Extensions.Logging.Console/11.0.1
- https://www.nuget.org/packages/Microsoft.Extensions.Options/11.0.1
- https://www.nuget.org/packages/OpenAI/2.9.0
- https://www.nuget.org/packages/OpenAI/2.9.1
