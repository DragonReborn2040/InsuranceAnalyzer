# Phase 3E.4 — SQL Server persistence integration tests and stabilization

## Baseline and boundaries

Repository: DragonReborn2040/InsuranceAnalyzer, branch master,
commit `167c724c94a7ab1ae9d3ccb8ef998ba36b536023` (previous
Phase 3E.3 commit c91ba6a plus the follow-up that added the persisted
authorization/recovery contract).

User verified 325 cases (324 passing, no failures, one expected manual OCR
skip), seven AI tables, unique Running-state index, approval consumption
and history indexes, no duplicate active rows, and existing document
functionality.

This phase supplies SQL Server integration verification and targeted
stabilization. No new migrations, UI, background workers, actual OpenAI
calls, policy data promotion or security warning suppression. AI remains
disabled by default. Integration tests use synthetic SQL rows and temporary
files; fake providers never create an OpenAI client.

The patch-generation environment has no .NET SDK or SQL Server. The
source review and patch forward/reverse checks are performed here; actual
compilation, test discovery/execution, dependency restore/audit and live
database checks require local verification. All test counts are projections.

## Review findings

| Finding | Disposition |
| --- | --- |
| IE-01: Phase 3E.2/3E.3 tests mostly use a fake store or relational model without SQL | Add opt-in tests using actual migrations, SQL Server transactions, independent EF contexts and application gates. |
| IE-02: document file removed before SQL DELETE/audit writes were validated | Execute SQL SaveChanges inside existing transaction before physical removal. SQL failure now leaves file untouched; storage failure before removal rolls back SQL. |
| IE-03: caller cancellation between successful file removal and commit could leave a false failure/missing file | Cancellation checked before file removal; once irreversible removal begins, finish bounded independent SQL commit. If commit is not confirmed, report explicit reconciliation-required error and log numeric document ID only. |
| IE-04: no cross-resource transaction across local files and SQL Server | Residual: crash, uncertain commit, or a storage implementation that deletes then throws can still leave mismatch. No claim of atomic filesystem/SQL deletion. Document manual recovery below. |
| IE-05: vulnerability banner in user screenshot; EF Tools 11.0.1 while runtime/design/CLI are 10.0.15 | Align Web Tools to 10.0.15. Inspect actual restored package graph locally; do not guess vulnerable dependency or blindly update major versions. No audit suppression. |
| CR-04, CR-08, CR-09 / PE-01 | Verify SQL duplicate/replay, source change, actual lock contention, recovery and deletion. |
| PE-02, PE-03, CR-11, CR-12 | Preserve usage sanitizer, exact preview binding, separate proposals and existing contract/review. |
| CR-06 | Still open: benchmark accuracy, human verification, traceable acceptance and promotion. Technical execution success is not verified insurance data. |

### Deletion failure boundaries

The document-specific local and SQL application locks are retained. The
new sequence in PolicyDocumentService.DeleteAsync is:
1. Open short serializable transaction; refuse active Running run.
2. Load document, queue AI-history deletion audit if applicable, remove
   document and save SQL changes (still uncommitted).
3. Check cancellation, then remove the physical file.
4. Commit SQL with independent 30-second cancellation token; release locks.

This reduces the window in which SQL write failures can destroy a PDF.
A pre-removal storage exception causes transaction rollback, preserving
document/page/run/result/audit rows. The normal successful delete remains
unchanged to the user. Missing file behavior is unchanged.
A crash or commit acknowledgement failure after removal remains possible
because SQL and filesystem do not share a transaction. Do not automatically
retry an uncertain deletion. Stop relevant app instances, inspect the
document row and its StoragePath in a local read-only SQL session, verify
the file on disk, and consult the matching trusted backup. If the row
survived but the file is absent, restore the original file from that backup;
verify the correct SHA-256 before resuming. If the row is gone, inspect
audit and confirm removal. Never log private policy text, auto-delete files,
or blindly restore a production database. A durable file quarantine/outbox
and crash reconciliation is a separate broader storage lifecycle enhancement.

## Test design

17 opt-in SQL Server tests cover:

- Migration up, down to Phase 3E.1, and up to Phase 3E.3 on an isolated
  database with an existing synthetic document (no real consumption
  tombstones dropped).
- Committed admission before fake provider invocation and successful
  aggregate/usage/audit roundtrip; no promotion into verified policy data.
- Two separate gates and orchestration instances, provider held at a
  deterministic barrier, refusal of concurrent start and deletion.
- Transaction-owned document lock contention and cross-document approval
  lock contention, including replay after releasing the lock.
- Sequential duplicates, global approval identity replay across documents,
  explicit repeat with fresh authorization and audit events.
- Stale source before admission and during fake provider call, preserving
  known usage but withholding proposal.
- Cancellation after fake provider returns; terminal state and consumed
  authorization retained.
- Manual interrupted-run recovery (synthetic timestamps, no two-hour wait),
  stale rowversion rejection and fresh approval for explicit repeat.
- Actual SQL constraint failure in audit insert during start and terminal
  commit preparation; verify all writes in the affected transaction roll
  back. Constraints are injected ONLY into the test DB and removed afterward.
  Re-execution after a proven rolled-back start is safe; completion retry
  is a test-only known-local rollback with identical stored result, not a
  production provider retry strategy.
- Unique filtered Running index and unique approval hash/RunId constraints
  reject direct writes bypassing application admission.
- Document/page/result/evidence/quality flag/usage/authorization cascades,
  audit and consumed identity retained, even replay after deletion refused.
- SQL write failure before file removal and storage failure before removal,
  transactional rollback; normal deletion after simulated failure.
- Mock-only execution metadata and duplicate detection.
- Disabled execution and ordinary non-AI deletion produce no AI rows/events.
- Caller cancellation at physical removal does not cancel terminal commit.

Five ordinary safety cases verify that missing configuration, non-master
catalog, remote host, attach file and failover configuration are rejected,
and pooling/ambient enlistment disabled. No connection is made by these
safety tests.

### Isolation

SqlServerFact skips tests by default. With the opt-in environment variable
set, bad credentials, unsupported server, permission failures, migration
or assertion failures are actual failures rather than silently skipped.
No appsettings, user secrets, production database connection string or
application storage root are loaded. The test connection must target master
on a local default/named instance. The harness verifies SQL Server machine
name against the current machine and product major version >=16 (SQL Server
2022 or newer). It explicitly creates a different
`InsuranceAnalyzer_3E4_Test_<random GUID>` database per test, migrates it,
and drops only the database created by that fixture. No production database
drop, truncation, migration or modification. No Testcontainers or Docker.
The account needs CREATE DATABASE and ability to migrate/drop its own test
databases. Use a dedicated local login if practical. No secrets in Git,
environment machine-wide settings, files, screenshots, or chat.

Repeated DB creation takes time and disk space. Avoid running the opt-in
suite on a production instance. If a test is forcibly stopped or a create/drop
operation is interrupted, a random test DB may remain. Inspect in SSMS:

    SELECT name, create_date
    FROM sys.databases
    WHERE name LIKE 'InsuranceAnalyzer[_]3E4[_]Test[_]%';

Only remove a specifically identified disposable test database after verifying
it belongs to the interrupted run and no tests are active. Never use a mass
drop script. Test temporary files have a separate random temporary directory
and normal fixture disposal removes them. A forced stop may leave synthetic
files in the temp directory. No real PDFs are used.

## Apply locally

From Developer PowerShell in the solution directory (change download path if
needed):

    git switch master
    git pull --ff-only
    git rev-parse --short HEAD
    git status --short
    git apply --check "$HOME\Downloads\InsuranceAnalyzer_Phase3E.4.patch"
    git apply "$HOME\Downloads\InsuranceAnalyzer_Phase3E.4.patch"
    git diff --check
    dotnet restore InsuranceAnalyzer.slnx
    dotnet build InsuranceAnalyzer.slnx --no-restore

Expected baseline HEAD is 167c724; if different, review before applying.
The patch includes this document. No Add-Migration or Update-Database is
needed for the working InsuranceAnalyzerDB.

### First: normal regression test run, no SQL opt-in

    Remove-Item Env:INSURANCEANALYZER_SQL_TEST_CONNECTION -ErrorAction SilentlyContinue
    dotnet test InsuranceAnalyzer.slnx --no-build

Projected: 347 discovered cases, 329 passed, zero failures, 18 skipped
(17 intentionally opt-in integration cases + one existing manual OCR case).
This differs from the previous default of only one skip.

### Second: SQL Server opt-in (same Developer PowerShell session)

Stop other test runs. Application can remain closed. Use local SQL Server
2022 Developer, NOT a deployed/production SQL instance. Two alternatives:

**Windows integrated authentication** (if your Windows account has permission):

    $env:INSURANCEANALYZER_SQL_TEST_CONNECTION = 'Server=localhost;Database=master;Integrated Security=True;Encrypt=True;TrustServerCertificate=True'

**SQL Server login** (interactive credential prompt, no password in command
history; Windows PowerShell/Visual Studio Developer PowerShell):

    $cred = Get-Credential -UserName 'sa' -Message 'Local SQL Server integration test login'
    $builder = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $builder.DataSource = 'localhost'
    $builder.InitialCatalog = 'master'
    $builder.UserID = $cred.UserName
    $builder.Password = $cred.GetNetworkCredential().Password
    $builder.Encrypt = $true
    $builder.TrustServerCertificate = $true
    $env:INSURANCEANALYZER_SQL_TEST_CONNECTION = $builder.ConnectionString
    Remove-Variable cred,builder

Prefer a dedicated local test login with CREATE DATABASE and rights to its
own databases rather than sa where available. TrustServerCertificate here
is only for the local test connection. If using a named instance, substitute
e.g. localhost\SQLEXPRESS or your actual local machine name and instance.
The harness refuses any target catalog other than master. The actual test
DB names are generated internally.

Run the integration cases first:

    dotnet test InsuranceAnalyzer.slnx --no-build --filter "Category=SqlServerIntegration"

Expected: 17 passed, zero failures, zero skipped. SQL errors or timeouts
must be investigated; do not treat them as expected skips. Then do the
full suite in the same PowerShell session:

    dotnet test InsuranceAnalyzer.slnx --no-build

Expected: 347 cases, **346 passed, zero failed, 1 skipped** (manual OCR).
Afterward remove test credentials from the process environment:

    Remove-Item Env:INSURANCEANALYZER_SQL_TEST_CONNECTION -ErrorAction SilentlyContinue

Do not print the connection string. CLI execution avoids Visual Studio
Test Explorer caching environment-dependent skips. To run opt-in tests in
VS, launch it from an appropriately configured session and rediscover;
remove the environment variable afterward and close that instance.

## Package audit and EF alignment

The patch changes Microsoft.EntityFrameworkCore.Tools from 11.0.1 to
10.0.15, matching runtime SQL Server, Design and CLI tooling. This is version
alignment rather than a claim that it fixes the vulnerability warning.
Microsoft.Extensions.Options and Hosting 11.0.0 are noted; no speculative
downgrade is included. Determine the actual restored graph and advisory
before changing versions.

    dotnet list InsuranceAnalyzer.slnx package --vulnerable --include-transitive
    dotnet list InsuranceAnalyzer.slnx package --include-transitive

Review exact package name, resolved version, severity and advisory URL
(including transitive packages). If any warning persists, share only the
package/advisory output, not credentials or local private data. Do not
disable NuGetAudit, suppress advisories, or upgrade every package blindly.
Targeted remediation depends on actual results and may require a follow-up
patch and re-running all 347 cases. References:
- https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages
- https://learn.microsoft.com/en-us/ef/core/what-is-new/nuget-packages

## Manual and database regression after automated verification

- Verify no new pending migration using Get-Migration with Infrastructure
  project and Web startup. Existing application DB remains at
  20261222180000_AddAiExtractionDurability.
- In SSMS, verify test DB cleanup using the prefix query above, never
  delete production or unrelated databases.
- With AI disabled, launch existing UI; create/view policy, upload/view/
  download/parse/delete a disposable test document. Confirm original PDF
  handling, OCR diagnostics and no accidental AI rows/audit.
- Inspect counts before and after manual non-AI operations, using the Phase
  3E.3 count query. No new AI run, result, evidence, flag, authorization,
  usage, consumption or AI audit entry. Do not delete existing records
  simply to make counts zero.
- Review package audit findings. Phase closure requires the actual opted-in
  SQL run, clean regression and a decision on any confirmed vulnerabilities
  and residual filesystem/SQL recovery risk.

No direct commit or push was performed. Recommended commit message:

    Phase 3E.4: Add SQL Server persistence integration tests and stabilize deletion

CR-06 model accuracy and human review remain open for subsequent phases.
