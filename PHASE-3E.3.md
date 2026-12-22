# Phase 3E.3 — Durable Duplicate Detection, Approval Consumption and AI Audit Trail

## Verified baseline and scope

Repository: DragonReborn2040/InsuranceAnalyzer, master at
`87882f5624c1bfd58853bd70e07f8cb8df0eb2d5`.
User-verified Phase 3E.2: 298 test cases, 297 passed, zero failures, one
manual OCR integration skip. All six AI tables were empty; migration and
existing add/view/parse/delete functionality worked. No real policy content
is sent to an external provider in this increment.

This phase builds on the persisted lifecycle, not a new UI or background job.
AI remains disabled by default. No promotion of AI proposals into verified
policy entities, calculations, or financial advice. The application entry
point for future controlled execution is IAiPersistedExtractionService.
The legacy non-persisting orchestrator is still a trusted internal/test
seam and does not have the durable guarantees of the persisted entry point.

## Code review

| Finding | Disposition |
| --- | --- |
| CR-04: process-local gate cannot prevent attempts after restart or across hosts | Add database-owned admission locks, a filtered unique Running index, and durable attempt lookup. |
| CR-08: expiry and fingerprint alone permit replay | Require a nonempty approval identity for every persisted OpenAI approval. Atomically consume it once. Preserve identity digest after document deletion. |
| CR-09 / PE-01: source can change or deletion can race execution | Retain start/end source comparison and rowversion; participating document deletion acquires the document lock and refuses when a durable Running row exists. |
| PE-02: invalid usage details or unknown provider cost | Preserve existing sanitizer and admission estimate. Cancelled/failed attempts block implicit duplicate retry. Recovery does not invent usage. |
| New: interrupted Running rows can survive application failure | Explicit recovery service, age and rowversion guards, no automatic retry or worker takeover. |
| New: execution metadata lacks lifecycle audit events | Transactional metadata-only events in existing AuditLogs. |
| CR-11 / CR-12: exact preview binding, independent validation | Retained; the approval ID does not replace fingerprint, expiry, budget, source or contract checks. |
| CR-06 / PE-03: model accuracy and human verification | Open. Technical completion is not verification. No automatic approval or promotion. |
| EF tooling version skew | Web project has EF Tools 11.0.1 while runtime/design are 10.0.15. No dependency change in this increment. Validate/alignment in 3E.4. |

## Admission rules

Duplicate identity uses the existing document ID, provider, model,
prompt version and prepared source fingerprint. SQL Server string
comparisons follow the database collation (model/prompt case sensitivity
is not separately overridden). The history index is nonunique so explicitly
authorized attempts may coexist historically. No cross-document deduplication:
two identical uploads remain different documents.

Under a short serializable SQL transaction:
1. Acquire transaction-owned exclusive application lock scoped to the document.
2. For OpenAI, acquire a second lock scoped to the SHA-256 digest of the
   approval GUID. All writers use the same lock order (document, approval).
3. Re-read document and physical-page snapshot, and reject changed input.
4. Refuse any Running row for the document, irrespective of the extraction
   identity. Next refuse a consumed approval ID. Finally refuse an existing
   matching attempt unless a fresh explicit re-extraction approval permits it.
5. Validate consent again, create Running run, authorization metadata,
   consumption tombstone, estimated usage, and audit events, then commit.
6. Only after confirmed commit does the orchestrator recheck current AI
   enablement, configuration and authorization expiry and invoke the provider.
7. Terminal commit or cancellation uses its own short serializable transaction
   and document lock, plus the existing optimistic rowversion and source check.

No database connection or transaction remains open during the provider call.
A durable Running row blocks participating start/deletion/recovery operations.
The unique filtered index enforces at most one Running row even if competing
writes bypass the application lock. The lock timeout is zero for admission,
deletion and recovery, and five seconds for finalization. Unexpected DB errors
fail closed as persistence errors; never automatically retry an uncertain
provider call or a potentially committed admission.

Every matching attempt (including Failed/Cancelled/MockCompleted, and any
Pending rows already in history) blocks implicit repeat. Cost or configuration
changes alone do not justify another identical attempt. Changed source,
provider, model or prompt version makes a different attempt, subject to all
other admission checks. Normal mock calls cannot explicitly override duplicates;
only trusted OpenAI approval supports the re-extraction flag.

| Persisted refusal | Existing orchestration outcome | New run / provider call |
| --- | --- | --- |
| DocumentBusy | AlreadyInProgress | Neither |
| ApprovalAlreadyConsumed | AuthorizationRequired | Neither |
| DuplicateAttempt | Failed / RequestRejected | Neither |
| SourceChanged | StalePreparation | Neither |

Other preflight failures keep their existing outcome. RefusalReason is optional;
RunId is null on refusal (a database audit event may still exist).
Admission lock contention returns busy; the caller may review the state
and retry the **same approval identity** rather than minting a new one.

## One-time approval identity

AiPersistedAuthorization now requires ApprovalId (Guid). The future trusted
approval workflow must issue it once per positive decision and reuse it if
execution is resubmitted. AllowReextraction defaults to false; set it only for
a separately and explicitly approved repeat attempt. A new GUID alone is
not permission to repeat a duplicate. The old approval fingerprint checks
still bind the exact prepared input/configuration and cost. Neither field
is an authentication mechanism: a trusted caller must not fabricate approval.

AiAuthorizationConsumptions stores only the hashed random GUID (64 uppercase
hex characters, primary key), original RunId (unique), ConsumedUtc, and
ReextractionAuthorized. Consumption and run start are atomic; a rollback
does not consume a new approval. Once committed, a failure/cancellation or
configuration change does not refund the approval. This deliberate
conservatism avoids repeated possible provider charges.

No FK to the run: the minimal tombstone is retained after document deletion.
Existing detailed authorization/results/evidence/usage still cascade with
the document. Metadata retention, backups and restricted database access
matter; do not truncate the ledger, reseed run identities, or roll back this
migration on a populated database. Backup restoration to an earlier point
can lose later records; there is no cross-database global guarantee.
Pre-3E.3 runs cannot retroactively have IDs consumed, since no IDs existed;
their run history participates in duplicate detection.

## Explicit interrupted-run recovery

A crashed process can leave Running indefinitely. This is safer than assuming
the provider did not act. IAiInterruptedRunRecoveryService is registered but
has no endpoint, UI, scheduled task or automatic invocation. A trusted
maintenance caller must explicitly confirm all workers for the document have
stopped and there is no active provider call; stop other app instances first.
Read the run ID, document ID and eight-byte rowversion from the local database.
Recovery only accepts the same matching Running row, at least two hours after
StartedUtc, with explicit confirmation. Age is not proof that a worker is dead.
The process-local gate and DB lock also must be available.

Recovery marks the run Finished / Failed / Unexpected, records terminal time
and InterruptedRunRecovered audit, and retains the approval tombstone and
known usage. It does not contact a provider, manufacture a proposal or erase
unknown charges. A same-identity OpenAI retry requires new explicit approval
with AllowReextraction. Do not hand-edit run state as routine recovery.
No automatic lease, heartbeat, distributed worker fencing or background
reconciliation is claimed in this phase.

## Audit trail and deletion

Existing AuditLogs receives fixed event names:
- RunStarted, ReextractionStarted, ApprovalConsumed
- AdmissionBusy, AdmissionDuplicate, AdmissionReplay, AdmissionSourceChanged
- RunFinished, RunCancelled, InterruptedRunRecovered
- DocumentAiHistoryDeleted (successful deletion of a document with run history)

Lifecycle events commit with the corresponding database change. Admission
refusals observed inside a successfully locked database transaction are
recorded, but pure preflight, local gate refusal, DB lock contention and
failed transactions are not an exhaustive audit of all attempted calls.
Events contain only numeric document/run IDs, fixed action, UTC time and
allowlisted outcome/failure names. They exclude policy text, filenames,
fingerprints, approval IDs/digests, actor names, credentials, raw responses,
exception messages and pricing. Detailed authorization remains in its
existing distinct table. This is an application audit log, not a tamper-proof
ledger. Retained metadata survives document cascading deletion.

Document deletion keeps the prior file-first behavior and holds a transaction
and document lock over delete/save. This protects cooperating application
processes, but filesystem and SQL operations are not atomic. Direct database
or filesystem mutations can bypass application coordination. Remediation
for file/SQL mismatch and integration tests are Phase 3E.4.

## EF Core migration

New migration: 20261222180000_AddAiExtractionDurability
(previous: 20261222120000_AddAiExtractionPersistence).

Adds:
- AiAuthorizationConsumptions table, PK digest, positive RunId and hex checks,
  unique RunId index.
- IX_AiExtractionRuns_PolicyDocumentId, unique filtered on State = 'Running'.
- IX_AiExtractionRuns_PolicyDocumentId_Provider_Model_PromptVersion_SourceFingerprint,
  nonunique history lookup.

Existing six AI tables, relationships, prior indexes and existing AuditLogs
schema stay intact. No data is seeded or rewritten. A database containing
multiple Running rows for one document will fail the unique-index migration;
do not silently delete or recover records to make migration pass.

## Apply and verify locally (Windows / Visual Studio)

Use a clean checkout and place the downloaded patch outside the repository.
From Developer PowerShell (adjust the download location):

    git switch master
    git pull --ff-only
    git rev-parse HEAD
    git status --short
    git apply --check "$HOME\Downloads\InsuranceAnalyzer_Phase3E.3.patch"
    git apply "$HOME\Downloads\InsuranceAnalyzer_Phase3E.3.patch"
    git diff --check
    dotnet build InsuranceAnalyzer.slnx
    dotnet test InsuranceAnalyzer.slnx --no-build

The patch includes this document; do not separately overwrite it.
If HEAD differs from the documented baseline, review before applying.
Ensure AI remains disabled. Back up the SQL Server database and use a
disposable database for migration experiments. In SSMS, check existing runs:

    SELECT PolicyDocumentId, COUNT_BIG(*) AS ActiveCount
    FROM dbo.AiExtractionRuns
    WHERE State = 'Running'
    GROUP BY PolicyDocumentId
    HAVING COUNT_BIG(*) > 1;

Expected no rows. Review any unexpected Running rows before continuing.
In Visual Studio Package Manager Console:

    Get-Migration -Project InsuranceAnalyzer.Infrastructure -StartupProject InsuranceAnalyzer.Web

    Script-Migration -From 20261222120000_AddAiExtractionPersistence -To 20261222180000_AddAiExtractionDurability -Project InsuranceAnalyzer.Infrastructure -StartupProject InsuranceAnalyzer.Web

    Update-Database -Migration 20261222180000_AddAiExtractionDurability -Project InsuranceAnalyzer.Infrastructure -StartupProject InsuranceAnalyzer.Web

Inspect the generated script first; a migration is supplied, so do not run
Add-Migration. If the existing tooling version skew blocks migration, stop
and check EF Tools/runtime compatibility before changing packages.
Only a disposable database with no real consumption history should test
rollback. Rolling back removes replay protection and its records.

In SSMS (select InsuranceAnalyzerDB):

    SELECT MigrationId, ProductVersion
    FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;

    SELECT name FROM sys.tables WHERE name LIKE 'Ai%' ORDER BY name;

    SELECT OBJECT_NAME(object_id) AS TableName, name, is_unique, filter_definition
    FROM sys.indexes
    WHERE object_id IN (OBJECT_ID('dbo.AiExtractionRuns'),
                        OBJECT_ID('dbo.AiAuthorizationConsumptions'))
    ORDER BY TableName, name;

    SELECT 'Runs' AS TableName, COUNT_BIG(*) AS RowCount FROM dbo.AiExtractionRuns
    UNION ALL SELECT 'Results', COUNT_BIG(*) FROM dbo.AiExtractionResults
    UNION ALL SELECT 'Evidence', COUNT_BIG(*) FROM dbo.AiSourceEvidence
    UNION ALL SELECT 'QualityFlags', COUNT_BIG(*) FROM dbo.AiQualityReviewFlags
    UNION ALL SELECT 'Authorizations', COUNT_BIG(*) FROM dbo.AiExtractionAuthorizations
    UNION ALL SELECT 'Usage', COUNT_BIG(*) FROM dbo.AiUsageDiagnostics
    UNION ALL SELECT 'ConsumedApprovals', COUNT_BIG(*) FROM dbo.AiAuthorizationConsumptions
    UNION ALL SELECT 'AiAuditEvents', COUNT_BIG(*) FROM dbo.AuditLogs
      WHERE EntityName IN ('AiExtractionRun', 'AiExtractionDocument');

Expect seven AI tables, the migration ID, filtered unique index and ledger
unique RunId index. On the user's verified empty baseline, normal non-AI
operations should leave all eight counts at zero. Do not delete historical
records if counts differ.

## Automated test and regression verification

Projected suite (source count, not an executed result):
| Group | Added cases |
| --- | ---: |
| AiDurabilityTests (admission precedence, digest, locks, recovery, audit, model and migration) | 22 |
| AiPersistedExecutionTests (typed refusals / no provider calls, empty ID, explicit intent) | 5 |
| Total added | 27 |

Previous 298 + 27 = 325 total; expected 324 passed, 0 failed, 1 expected
manual OCR skip. Tests use synthetic metadata, fake providers/store and
SQL Server EF model/script generation without connecting to SQL Server.
Existing tests were updated for the required identity, migration head and
DI registration. The patch-generation environment has no .NET SDK or SQL
Server; actual build/test and migration execution are not claimed.

Manual regression with AI disabled:
- Start the existing Blazor app; view and create policies.
- Upload a test document; view, parse and inspect page diagnostics.
- Download and delete a test document; existing behavior should remain intact.
- Verify no new AI entries for ordinary non-AI functionality.
- Confirm AI remains disabled; no external API calls or new UI.
- Check working tree, stage only the intended changes and commit locally.

Phase 3E.4 must verify real SQL Server operations against isolated synthetic
fixtures: migration up/down (disposable database), two independent DbContexts/
application gates, simultaneous start and delete, global approval consumption,
duplicate identity and explicit repeat, rollback on failed start/terminal
writes, stale rowversion, interrupted recovery and subsequent retry, audit
atomicity, cascade/tombstone retention and file/SQL failure behavior. Test
provider invocation counts with fakes, not actual external requests. Also
review tool version alignment and operational recovery procedure. Continue
CR-06 quality benchmarks and human verification in subsequent phases.

Recommended commit message:
    Phase 3E.3: Add durable AI duplicate detection, approval consumption and audit trail
