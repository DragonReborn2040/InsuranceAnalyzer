# Phase 3E.1 — Persistence Architecture, Entity Design and EF Core Configuration

## Baseline and scope

GitHub compare verified that master is identical to
`4aa48c18e16072e3de2dc40c8435bc8c6b06ee03` (0 ahead, 0 behind).
The local read-only clone was checked at the same revision. User-verified
baseline: 256 tests, 255 passed, zero failed, one expected manual OCR skip.
Existing UI and processing were previously verified by the user.

This increment adds the persistence schema, model configuration, a pure
versioned proposal codec/evidence locator and offline tests. It does NOT
call SaveChanges, register a persistence service, start a run, invoke a
provider, alter a policy, expose AI in Blazor, or enable AI. The .NET 10
SDK and SQL Server are not installed in this patch-generation environment.
The migration and snapshot are manually authored to match the existing
EF Core 10.0.15 SQL Server mapping; they are not EF-scaffolded or executed
here. The offline checks below and actual local SQL Server validation
are mandatory before committing.

## Code review: Phase 3D.3 baseline

| Finding | Result / follow-up |
| --- | --- |
| CR-04 durable duplication | The singleton AiExecutionGate prevents overlapping calls only within one process. Run history and rowversion provide a foundation; no uniqueness constraint over a fingerprint, replay prevention, persistent lock, or audit implementation in 3E.1. Phase 3E.3. |
| CR-08 durable authorization | AiExtractionAuthorization currently conveys only an in-process fingerprint. Add run-scoped authorization metadata and a hash of the complete approved fingerprint, not the usable approval itself. Real local actor identification, expiration enforcement and exact preview approval remain 3E.2/3E.3/3F. |
| CR-09 snapshot consistency | The document snapshot reader is transactional, but the provider call occurs after the read. Persist the prepared source fingerprint and physical page/field locations; never bind historical evidence to replaceable OCR row IDs. Revalidate the snapshot at lifecycle boundaries in 3E.2. No guarantee of PDF-file integrity after an out-of-band edit. |
| CR-11 payload binding | The shared payload builder binds configuration, model, prompt, schema, source and actual transmitted strings. No execution path changes. Store provenance, not request body or credentials. |
| CR-12 independent validation | Persist a normalized external proposal only; failed and mock outputs remain run metadata, with valid diagnostics if any. Independent local review flags are separate from provider-supplied issues. No human-verification claim. |
| CR-06 model accuracy & human verification | Still OPEN. 3D.3 used canned synthetic output and lexical checks, not an actual model-quality benchmark. Carry forward independent semantic review, omissions/completeness, guarantee/condition/context verification and synthetic model evaluation. Phase 3F must not automatically promote proposals. |
| PE-01 sensitive data retention and deletion | PolicyDocumentService.DeleteAsync currently deletes the PDF before saving the SQL deletion. Keep existing behavior and a single SQL cascade path for all AI child records; avoid an FK to mutable pages. Before lifecycle integration, define delete-versus-running-extraction handling, failure/recovery and eventual audit retention. Never introduce a restrictive FK that strands a document after its file was deleted. |
| PE-02 diagnostics on exception path | ExecuteAsync validates result.Usage on the successful provider return path, but an AiExtractionException's Usage can be returned without the same check. Schema rejects negative/inconsistent usage; 3E.2 must sanitize both paths before any persistence and preserve valid estimate-only diagnostics. Existing default provider validates normal response usage. No orchestrator change here. |
| PE-03 technical review is not approval | Succeeded/Completed and zero local quality flags do not imply correct or complete information. Add explicit separation, proposal-only codec, and QualityReviewPerformed to distinguish null review from empty review. No human-verified entity or write path is introduced. |

No new external call, UI change, package upgrade, service registration, or
change to existing document extraction/financial tables.

## Architecture

The existing Application/Ai contracts remain provider-independent.
Core/Entities/Ai contains six SQL persistence entities, with no dependency on
Application or EF. Infrastructure/Persistence hosts configuration and the
pure AiProposalJson codec. The existing InsuranceAnalyzerDbContext is the
single SQL Server context. No runtime code calls the codec or writes the
new DbSets yet.

    InsurancePolicy
        |
        +-- PolicyDocument (existing)
                |
                +-- PolicyDocumentPage (existing)
                |
                +-- AiExtractionRun (0..many)
                         |
                         +-- AiExtractionAuthorization (0..1)
                         +-- AiUsageDiagnostic (0..1)
                         +-- AiExtractionResult (0..1, proposed only)
                                   |
                                   +-- AiSourceEvidence (0..many)
                                   +-- AiQualityReviewFlag (0..many)

All child ownership is required; the 0..1 dependents use their parent's key
as their own primary key. Document deletion cascades through the tree;
there is no second path via InsurancePolicy or PolicyDocumentPage, and no
FK to PolicyBenefit, PolicyClause, PolicyCalculation, or existing
human-entered values. Deleting a policy/document removes its AI proposals
and associated metadata, not just their file. This is an explicit current
retention decision to preserve deletion behavior and minimize sensitive
data retention. Non-content audit retention and purge behavior must be
reviewed in 3E.3; the design is not an immutable audit ledger.

| Entity / table | Key and design |
| --- | --- |
| AiExtractionRun / AiExtractionRuns | bigint identity Id; required document FK; provider, model, prompt version, source SHA-256, lifecycle state, outcome, eligibility, failure kind, UTC timestamps, required rowversion. Non-unique (PolicyDocumentId, CreatedUtc) history index. |
| AiExtractionResult / AiExtractionResults | RunId shared PK/FK; extraction status, positive contract version, proposal JSON object, QualityReviewPerformed. No human approval column. |
| AiSourceEvidence / AiSourceEvidence | Composite PK (ResultId, FieldPath, SourceOrdinal); one-based physical page; index (ResultId, PageNumber). Canonical excerpt is in proposal JSON, not duplicated. |
| AiQualityReviewFlag / AiQualityReviewFlags | Composite PK (ResultId, Ordinal); fixed local code, field path and JSON array of physical page numbers. Flags may have an empty page array (e.g. EmptyFinding). |
| AiExtractionAuthorization / AiExtractionAuthorizations | RunId shared PK/FK; SHA-256 of entire authorized fingerprint, opaque local actor reference, consent version, authorized UTC and optional expiry. This is evidence of authorization metadata, not a bearer token, credential, or valid consent by itself. |
| AiUsageDiagnostic / AiUsageDiagnostics | RunId shared PK/FK; nullable input/output/cached/total token counts, required maximum estimated cost USD and optional reported cost USD using decimal(28,12). Absence is not zero. |

No table is seeded. No legacy documents are backfilled. No migration
automatically starts a run. Run state strings are Pending, Running,
Finished, Cancelled. Outcome uses terminal orchestration enum names
(Ready belongs to preview only); eligibility/failure kinds use their
existing contract enum names. Provider is Mock or OpenAI. Missing documents
cannot have a run FK: pre-run failures can be returned without storing
a run; define logging policy in 3E.2/3E.3. Model, prompt and source
fingerprint can be absent for blocked/preparation failures but must be
captured for completed real runs in 3E.2. StartedUtc can be absent for a
finished/cancelled run that never began provider execution. Enforce
UTC from the trusted lifecycle writer (SQL datetime2 does not store a
timezone). Rowversion detects concurrent modifications of a run; it is
not a lock or per-document uniqueness guarantee.

### Constraints and indexes

- All six tables have PKs, required FKs and only the single cascade path
  above. Shared primary keys enforce at most one result, authorization and
  usage record per run. No persistent duplicate detection yet.
- CHECK constraints constrain enum-like names, run state/timestamp combinations,
  SHA-256 uppercase hex shape, positive evidence pages and nonnegative
  source/flag ordinals. String lengths bound the indexed fields; the
  composite evidence key is within SQL Server index limits.
- SQL Server 2022 ISJSON(value, OBJECT/ARRAY) guards basic JSON shape.
  These checks do NOT validate semantic content, confidence, dates,
  consistency with other columns, or positivity of every array member.
- Token availability is all-or-none for input/output/total; cached count
  may be independently unavailable when usage exists. Nonnegative counts
  and exact sum checked with bigint arithmetic to avoid overflow;
  cached count <= input. Cost nonnegative; reported cost only with usage.
  ReportedCostUsd follows existing Application naming: it is calculated using
  configured prices, not an invoice or necessarily all-attempt billing.
  Fixed decimal scale rounds any extra fractional digits on persistence.
- DbSet and snapshot use explicit table names. No cross-table check constraint
  attempts to enforce lifecycle transitions or consent; aggregate consistency
  and valid enum casing must also be enforced by the trusted writer.

## Proposal contract v1 and evidence

A normalized AiPolicyExtractionResult is a nested typed contract containing
optional fields, nullable values, status, provider confidence, alternatives,
individual evidence, financial terms and provider issues. Flattening these
into a PolicyBenefit or surrender calculation would lose uncertainty and
risk presenting AI proposals as facts.

AiProposalJson is an internal, pure helper, not an EF service:
- Encode accepts OpenAI Completed, NeedsReview or NoFindings with a positive
  document ID. It serializes PascalCase property names, string enums and
  typed amounts/dates; null fields may be omitted, and Usage is stripped.
  Store contract version 1 with the payload. Do not store transport JSON.
- Decode rejects unknown versions and mock/failed payloads, and rejects
  embedded usage. It is a deserializer, NOT a contract/privacy validator.
- EvidenceLocations enumerates the exact Sources arrays including
  alternatives and provider issue sources; field path is PascalCase
  (matching the quality-review paths), source ordinal is zero-based, page
  is one-based. Example: SurrenderValues[0].Amount.Alternatives[1],
  source 0, page 3. Index rows refer to the corresponding JSON list element.
  They do not prove that evidence was correct or complete.
- No value, original/full page text, or excerpt is copied into the
  evidence index. Local quality flags separately have Code, FieldPath and
  PageNumbersJson, with no excerpt or provider message. Preserve
  QualityReviewPerformed = true when the external local screen ran, even
  if flags are empty; false when it did not run.
- Phase 3E.2 owns atomic construction of the result and indexes: call
  codec only on validated/normalized external output, tie JSON identity,
  provider, version and status to the run, populate evidence for every
  source and flag page array in deterministic order, verify all physical
  pages against the approved snapshot; never write partial children.
  Preserve alternatives, nulls, terms and exact excerpts. No mock/failed
  results or invalid usage should become proposals. Use explicit transactions
  around local writes but never hold a transaction during an external call.

Human-verified findings must have an independent review record/provenance
and a deliberate promotion operation in a later phase. A successful run,
a technical Completed extraction, or an empty flag list does not mean
verified. No human-approved values, reviewer identity for verified content,
or promotion API is implemented here.

## Privacy and authorization boundaries

Treat even normalized output and source excerpts as sensitive; masking is
not proof that content is de-identified. Use local SQL Server access controls,
least privilege, encrypted connections, restricted disks/backups and no
sensitive-data logging. Do not expose these tables through an HTTP route,
Blazor page or general logging. No encryption-at-rest feature is installed
by this patch; decide database/backup encryption prior to storage of real
documents.

Do not persist original/masked full page snapshots, prompt/preview text,
provider responses, API keys, exception messages or actual reusable approval
fingerprints. Store uppercase SHA-256 of the entire approved fingerprint
(UTF-8) as ApprovedFingerprintHash; retain an opaque actor identifier only
from a trusted positive decision, never invent one from a preview. The
source digest and approval hash are sensitive metadata and not equivalent
to cryptographic user authentication. Enforce identity, consent expiry,
one-time use, snapshot revalidation and duplicate handling in later increments.
Keep Enabled=false and AllowExternalAi=false. No real document transmission.

## Migration and local acceptance

**Migration:** 20261222120000_AddAiExtractionPersistence.
It creates only the six new tables and their indexes, FK and CHECK constraints;
Down drops those six tables in dependency order. The previous migration
is 20261124140512_AddPolicyDocumentPages. The model snapshot and migration
designer are included; do NOT run Add-Migration for this phase again.

### 1. Apply patch and build

From a clean master at 4aa48c1, in PowerShell:

    git status --short
    git rev-parse --short HEAD
    git apply --check --whitespace=error-all "C:\path\InsuranceAnalyzer_Phase3E.1.patch"
    git apply "C:\path\InsuranceAnalyzer_Phase3E.1.patch"
    git diff --check
    git status --short
    dotnet build InsuranceAnalyzer.slnx
    dotnet test InsuranceAnalyzer.slnx --no-build
    dotnet test InsuranceAnalyzer.Tests/InsuranceAnalyzer.Tests.csproj --no-build --filter FullyQualifiedName~Persistence

Review the full suite, not just the filter. 20 new test cases are supplied
(14 model/migration and 6 codec cases). Expected totals, not executed:
276 discovered, 275 passed, zero failures, one expected manual OCR skip.

These tests inspect SQL Server relational metadata, PK/FK shapes, indexes,
precision, rowversion, nullable usage, enum values, legacy relationships,
migration snapshot drift (HasPendingModelChanges), forward/rollback/
idempotent SQL generation without a live DB, and proposal JSON/evidence
fidelity with fictional values. They do not execute SQL constraints or
persist rows. That coverage belongs to Phase 3E.4.

### 2. Review migration SQL and update a test database first

Stop the running web app. Back up the existing SQL Server database and
confirm the connection string is pointed to the intended local development
database. Prefer a restored test copy. SQL Server 2022 (16.x) is required;
check database compatibility level 160 for the new JSON constraints.
In SSMS:

    SELECT @@VERSION;
    SELECT DB_NAME() AS DatabaseName, compatibility_level
    FROM sys.databases WHERE name = DB_NAME();
    SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;

Confirm all previously committed migrations are applied through
20261124140512_AddPolicyDocumentPages. If the schema/history is not as
expected, stop and reconcile (do not recreate or delete the DB).

In Visual Studio Package Manager Console (startup project InsuranceAnalyzer.Web):

    Get-Migration -Project InsuranceAnalyzer.Infrastructure -StartupProject InsuranceAnalyzer.Web
    Script-Migration -From 20261124140512_AddPolicyDocumentPages -To 20261222120000_AddAiExtractionPersistence -Project InsuranceAnalyzer.Infrastructure -StartupProject InsuranceAnalyzer.Web -Output C:\temp\InsuranceAnalyzer_3E1.sql
    Update-Database -Migration 20261222120000_AddAiExtractionPersistence -Project InsuranceAnalyzer.Infrastructure -StartupProject InsuranceAnalyzer.Web

Create the script directory first or choose an existing local directory.
Review the generated script: six CREATE TABLEs, new CHECKs/FKs/indexes and
migration history insertion, no DDL against existing business tables.
Do not run Update-Database if build, snapshot test or SQL review fails.

CLI alternative if dotnet-ef 10.0.15 is installed and available:

    dotnet ef migrations has-pending-model-changes --project InsuranceAnalyzer.Infrastructure --startup-project InsuranceAnalyzer.Web
    dotnet ef migrations script 20261124140512_AddPolicyDocumentPages 20261222120000_AddAiExtractionPersistence --project InsuranceAnalyzer.Infrastructure --startup-project InsuranceAnalyzer.Web --output Phase3E1.sql
    dotnet ef database update 20261222120000_AddAiExtractionPersistence --project InsuranceAnalyzer.Infrastructure --startup-project InsuranceAnalyzer.Web

Use either PMC or CLI; not both for the update. Use the existing local
development secret/configuration mechanism for the connection string.
Avoid placing credentials in commands, repo files, or this document.

### 3. Verify in SSMS and regress the app

    SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;
    SELECT name FROM sys.tables WHERE name LIKE 'Ai%' ORDER BY name;
    SELECT OBJECT_NAME(parent_object_id) AS TableName, name,
           delete_referential_action_desc
    FROM sys.foreign_keys
    WHERE OBJECT_NAME(parent_object_id) LIKE 'Ai%';
    SELECT OBJECT_NAME(parent_object_id) AS TableName, name, is_disabled, is_not_trusted
    FROM sys.check_constraints
    WHERE OBJECT_NAME(parent_object_id) LIKE 'Ai%';
    SELECT 'AiExtractionRuns' AS TableName, COUNT_BIG(*) AS RowCount FROM dbo.AiExtractionRuns
    UNION ALL SELECT 'AiExtractionResults', COUNT_BIG(*) FROM dbo.AiExtractionResults
    UNION ALL SELECT 'AiSourceEvidence', COUNT_BIG(*) FROM dbo.AiSourceEvidence
    UNION ALL SELECT 'AiQualityReviewFlags', COUNT_BIG(*) FROM dbo.AiQualityReviewFlags
    UNION ALL SELECT 'AiExtractionAuthorizations', COUNT_BIG(*) FROM dbo.AiExtractionAuthorizations
    UNION ALL SELECT 'AiUsageDiagnostics', COUNT_BIG(*) FROM dbo.AiUsageDiagnostics;

Six new tables, six required cascade FKs, enabled/trusted CHECKs, six zero
row counts expected. Compare previous policy/document/page counts before
and immediately after migration. With AI disabled:
- Open policy list/detail and add/edit a fictional policy.
- Upload a text PDF and a scanned test PDF; verify existing PdfPig/PaddleOCR
  processing, extraction source, quality and diagnostic presentation.
- Check document download, delete a disposable document and confirm no
  orphaned pages. Do not delete real data just to test this.
- Check no AI navigation/UI, requests or auto-persistence; six AI tables
  remain empty even after normal existing operations.
- Run full automated suite again after the update.

Optional rollback rehearsal ONLY on the disposable DB, before any valuable
AI data is stored: Update-Database targeting
20261124140512_AddPolicyDocumentPages (same project/startup args), verify
the six AI tables are gone and existing rows remain, then reapply the new
migration. Down is destructive for AI rows: never use it on a populated
database without backup and explicit intent.

## Files and commit

New: six Core/Entities/Ai classes; AiPersistenceConfiguration.cs;
AiProposalJson.cs; migration .cs and .Designer.cs; two Persistence test
classes and this document. Modified: InsuranceAnalyzerDbContext.cs and
InsuranceAnalyzerDbContextModelSnapshot.cs. No application/UI/options/old
migration changes.

Commit only after local build, tests and SQL/regression verification:

    git add InsuranceAnalyzer.Core InsuranceAnalyzer.Infrastructure InsuranceAnalyzer.Tests PHASE-3E.1.md
    git diff --cached --check
    git commit -m "Implement Phase 3E.1 AI extraction persistence architecture and EF Core schema"

Next: Phase 3E.2 — extraction lifecycle and transactional aggregate persistence;
3E.3 — durable duplicate detection and audit trail; 3E.4 — SQL Server
integration tests, migrations and stabilization. CR-06 remains open for
model accuracy and human verification.
