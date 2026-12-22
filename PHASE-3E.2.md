# Phase 3E.2 — Extraction Lifecycle and Transactional Persistence

## Baseline

GitHub master is at 54cb20847fabc7d3077f6302adbc3e6f15e4ada3.
The user verified Phase 3E.1 migration, all six tables, 276 automated cases
(275 passing, zero failures, one expected manual OCR skip), and existing
document add/view/parse/download/delete workflows. This increment preserves
the Phase 3E.1 model and all migrations. No new migration is required.

The previous patch's 15 files are present in master. The additional commit
upgraded Microsoft.EntityFrameworkCore.Tools in the web project to 11.0.1
while runtime/design packages remain 10.0.15. No changes to package versions
in this increment: resolve version alignment during 3E.4.

The patch-generation environment lacks the .NET SDK and SQL Server. Source
review, git apply/check and reverse-apply checks are performed here; the
build, automated test suite and real SQL transactions must be verified
locally. The tests use synthetic values, direct fake providers and a fake
store boundary, not real insurance documents or external API calls.

## Review findings and disposition

| Finding | Phase 3E.2 treatment |
| --- | --- |
| PE-01 deletion during extraction | PolicyDocumentService.DeleteAsync now shares the singleton per-document gate with both extraction entry points and terminal persistence. Busy deletion fails safely before touching the file or database. Existing file-first deletion behavior is unchanged; file/SQL failure recovery remains outstanding. |
| PE-02 exception usage | Common AiUsageValidation sanitizes both returned and exception diagnostics, including decimal(28,12) range. Invalid details are discarded; valid estimate-only diagnostics retained. Applies to the existing non-persisting path too. |
| PE-03 technical success is not human approval | Persisted proposed output is separate from existing policy data. No promotion, human review decisions or financial calculation path added. |
| CR-04 durable duplicates | Existing in-process gate extends through local terminal transactions. Sequential repeat approval, cross-process coordination, persistent locks and deduplication remain 3E.3. |
| CR-08 authorization | New explicit local actor, consent version, positive approval time and expiry; validate UTC, expiry, metadata and exact approved fingerprint. Store only SHA-256 hash of full fingerprint with metadata. No authenticated identity, one-time consumption, durable duplicate checks or consent UI yet. |
| CR-09 source snapshot | Start and terminal writes re-read the document and physical pages under short SQL serializable transactions using the same preparation and digest algorithm. Reject changed source before provider or withhold proposal at completion. No locks across external call; no out-of-band file checksum, authenticated review or cross-process deletion guarantee. |
| CR-11 payload binding | Use a single orchestrator core, captured configuration and original exact approval. Recheck enablement/configuration/expiry after the run start transaction. Existing provider revalidates effective outbound payload. |
| CR-12 independent validation | Retain contract/evidence validation and quality review; revalidate candidate against same prepared source during aggregate mapping. Mock and failed runs never write proposal rows. |
| CR-06 model accuracy/human verification | Still open, no model benchmark or review UI; no financial action based on proposed values. |

## Entry points and why there are two

Application/Ai/AiPersistedExtraction.cs exposes IAiPersistedExtractionService
as the production-oriented **explicit persisted execution** interface:

- PrepareAsync(documentId, cancellationToken) delegates to the existing
  preview service. It does not persist, grant consent or invoke a provider.
- ExecuteAsync(documentId, authorization, cancellationToken) returns an
  AiPersistedExtractionResult with nullable RunId and AiOrchestrationResult.
  A refusal before a run is created has RunId = null. A successful return
  with RunId means final local persistence has been confirmed, not that the
  AI findings are correct or complete.
- Existing IAiExtractionOrchestrator remains a non-persisting, trusted
  infrastructure/testing seam to preserve Phase 3D behavior and tests.
  Both paths use the same orchestrator core, provider checks, quality review,
  usage sanitizer and gate. Future application features should call the
  **persisted** service; the old seam does not acquire durable consent metadata
  and is not an application endpoint.

Registration is scoped through AddPolicyAiExtraction. The gate and factory
remain singleton. Production resolves AiRunStore with
IDbContextFactory<InsuranceAnalyzerDbContext>. No DbContext is retained
across an external API request. Neither upload nor Blazor calls the new
service. No scheduled work, new UI, HTTP endpoint or background runner.

## Lifecycle and transaction boundaries

    Prepare (read only)
        |
    Execute / acquire per-document gate (no queue)
        |
    Current config + eligibility + approved fingerprint + budget
    + trusted local consent metadata (external only)
        |
    [SQL transaction 1: SERIALIZABLE]
      Re-read source and compare exact prepared digest
      Insert Running run (identity + rowversion)
      Insert authorization digest + estimate-only usage (external only)
      Commit before provider construction or execution
        |
    Recheck current enablement, config identity, approval expiry
        |
    Provider invocation with captured original approved payload
      No open DB transaction
        |
    Existing contract validation + normalization + local quality review
        |
    [SQL transaction 2: SERIALIZABLE]
      Load Running run; check captured rowversion, identity and source
      Re-read source; if changed, suppress proposal, retain safe diagnostics
      Build full proposal + evidence + quality flags before attaching rows
      Update usage and terminal state; one SaveChanges
      Commit the aggregate or roll back together
        |
    Return committed run ID and result; release gate

The first transaction has two SaveChanges calls because the identity key
is required for the shared-PK dependents; both are inside one transaction.
No pending partially-created run is committed. The phase starts directly
in Running (CreatedUtc = StartedUtc); Pending remains a reserved state
for future scheduling. It is not necessary to create a Pending row for a
preflight refusal. A missing document, blocked configuration, invalid
metadata/approval, stale start snapshot or invalid request returns without
creating a run. A change after transaction 1 but before execution produces
a terminal run with Disabled/StalePreparation/AuthorizationRequired as
appropriate, with no provider call. A later successful run may return a
proposal only if its final transaction commits.

Result mapping uses AiProposalJson v1, including alternative-specific
evidence; verifies document, provider, status, source digest and flags;
revalidates the contract against the current identical prepared snapshot;
indexes every cited source location and verifies flag/evidence pages against
usable physical pages. The normalized result and local flags remain
distinct. QualityReviewPerformed=true for accepted external output (even
no flags); mock completion only records a run, with no real proposal or
usage. Failure, stale source and cancellation never introduce a proposal.
No AI values are written into PolicyBenefits, PolicyClauses or calculations.

| Outcome | Persistence |
| --- | --- |
| Disabled / NotEligible / AuthorizationRequired / StalePreparation before start | No new run, no remote call |
| AlreadyInProgress | No second run; no provider invocation |
| MockCompleted | Finished run only, identified as mock; no approval, usage or proposal |
| Succeeded / RequiresReview / NoFindings | Finished run, normalized external proposal and evidence/flags; usage updated |
| Failed after start | Finished run, safe enum failure and usage only |
| Source changed after provider returns | Finished/StalePreparation, no proposal, retain valid usage |
| Caller cancellation before terminal commit begins | Best-effort Cancelled run, no proposal; rethrow cancellation after confirmed cleanup |
| Persistence uncertain/fails | Fixed AiPersistenceException with known RunId if available, no success returned; never retry provider automatically |

The rowversion returned at start is compared again when closing; EF's
tracked original rowversion also participates in the UPDATE predicate. A
missing or changed run is not silently recreated or overwritten. SQL
errors, transaction conflicts, rollback/commit failures and unknown commit
outcomes are not sent to the user as raw exception messages.

Cancellation handling uses a separate 30-second token to attempt closing
the run after caller cancellation. If the terminal transaction has begun,
it wins over late caller cancellation; its confirmed outcome is returned.
If cleanup/terminal write fails or times out, throw AiPersistenceException;
a run may remain Running or a commit may have occurred despite uncertainty.
A crash or uncertain commit is not resolved by issuing another external call.
No durable recovery process or audit ledger yet; 3E.3/3E.4 must address
orphaned Running rows, ambiguous commits and duplicate/replay policies.

## Authorization and privacy

AiPersistedAuthorization is a normal class, not a record exposing its
fingerprint in generated ToString. Supply a trusted opaque local actor
reference, consent version, AuthorizedUtc and mandatory future ExpiresUtc
(in UTC) plus the exact preview fingerprint. These are assertions from a
trusted in-process positive decision, NOT authentication and not an
authorization service. No automatic approval, invented actor, or approval
reconstruction from a payload digest. External execution validates exact
fingerprint structure (two uppercase SHA-256 digests) and matching preview
semantics, timestamp validity and bounded nonblank actor/version. Consent
may expire after start; execution checks again. An approved request is not
auto-generated or inferred from Enablement. Mock rejects external approval.

The full fingerprint is never stored; persist its SHA-256 uppercase digest,
not reusable authorization. Model/prompt version, source digest and
eligibility trace exact captured provenance. No raw prompt, full page
snapshot, credentials, transport JSON, raw exceptions, or raw approval
fingerprint in database. Proposal excerpts may still be sensitive; protect
local DB/backups, do not enable sensitive logging or make them public.

AiUsageValidation uses schema range, valid total/cache relationships and
cost nonnegativity. The maximum estimated cost persisted before execution is
the exact authorized preview estimate; do not overwrite it with provider
values. Update optional input/output/cache/total/reported cost only with valid
diagnostics; unknown remains null. Cancellation before a response keeps the
estimate-only row. Actual API retries may incur costs not reported by the
final response; no invoice reconciliation yet. Do not transmit real policies
in this phase. Keep Enabled=false and AllowExternalAi=false.

## Deletion and concurrency

DeleteAsync takes the same per-document in-process gate before any file or
SQL operation and releases it in finally. While run start, provider call,
finalization or another delete owns it, delete returns a fixed busy error.
Existing UI already handles exceptions, so no UI code changes. Unrelated
documents can proceed independently. If local delete begins first the AI
execution returns AlreadyInProgress. Once a run is finished and the gate is
released, normal deletion remains unchanged; Phase 3E.1 cascading FKs remove
the run and dependent rows with the document. No durable locks, no persistent
duplicate detection, no policy deletion changes; external DB edits or multiple
processes need further coordination. The file-first delete ordering is
unchanged and still requires 3E.4 reconciliation if SQL deletion fails.

## Tests and verification

22 new xUnit cases (20 facts and one two-case theory) cover:
disabled/missing/expired consent and no writes; start-before-provider;
mock semantics; stale start and stale finish; configuration change during
start; initial persistence failure; terminal persistence failure without
provider retry; invalid and valid exception usage; caller cancellation and
cleanup failure; gate held through terminal persistence and busy document
deletion; actual scoped service registration without connecting to a DB;
late caller cancellation; legacy non-persisting orchestration; proposal,
source, flag and authorization mappings; usage storage limits.

Projected total: 298 tests, 297 passed, zero failed, one expected manual
OCR integration skip. These counts are projections until local execution.
The fake-store tests do not prove SQL rollback, cascade, rowversion,
isolation or actual schema writes. Real SQL Server aggregate/rollback/
concurrency integration coverage belongs to Phase 3E.4. The 3E.1
HasPendingModelChanges and migration SQL tests should continue to pass.

### Apply/build/test (PowerShell, clean master at 54cb208)

    git status --short
    git rev-parse --short HEAD
    git apply --check --whitespace=error-all "C:\Downloads\InsuranceAnalyzer_Phase3E.2.patch"
    git apply "C:\Downloads\InsuranceAnalyzer_Phase3E.2.patch"
    git diff --check
    git status --short
    dotnet build InsuranceAnalyzer.slnx
    dotnet test InsuranceAnalyzer.slnx --no-build
    dotnet test InsuranceAnalyzer.Tests/InsuranceAnalyzer.Tests.csproj --no-build --filter FullyQualifiedName~AiPersistedExecutionTests

No migration commands are needed. Verify the prior migration remains applied:

    SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;

Current expected last migration: 20261222120000_AddAiExtractionPersistence.

Run existing application with AI disabled. Verify policy/document grid,
add, view, upload and parse a text PDF and scanned test PDF, inspect page
diagnostics, download and delete a disposable document. No new AI UI, no
automatic provider call, no AI records created by those flows. Check the six
tables remain unchanged (empty on the phase 3E.1 baseline):

    SELECT 'Runs' AS TableName, COUNT_BIG(*) AS RowCount FROM dbo.AiExtractionRuns
    UNION ALL SELECT 'Results', COUNT_BIG(*) FROM dbo.AiExtractionResults
    UNION ALL SELECT 'Evidence', COUNT_BIG(*) FROM dbo.AiSourceEvidence
    UNION ALL SELECT 'Flags', COUNT_BIG(*) FROM dbo.AiQualityReviewFlags
    UNION ALL SELECT 'Authorizations', COUNT_BIG(*) FROM dbo.AiExtractionAuthorizations
    UNION ALL SELECT 'Usage', COUNT_BIG(*) FROM dbo.AiUsageDiagnostics;

Do not manually enable real OpenAI, add UI triggers or send a policy PDF.
The new service is exercised by automated synthetic tests, not exposed to
the UI. Do not directly insert/alter production test rows to simulate
transactions; controlled real-DB tests are deferred.

## Commit and follow-up

New Application contract, scoped persisted service, validation helper,
internal EF run store/mapping and 22 tests. Modified orchestration, DI,
gate and document service only; no .csproj, EF model, schema, settings, UI,
prompt or calculation engine changes.

After successful verification:

    git add InsuranceAnalyzer.Application InsuranceAnalyzer.Infrastructure InsuranceAnalyzer.Tests PHASE-3E.2.md
    git diff --cached --check
    git commit -m "Implement Phase 3E.2 AI extraction lifecycle and transactional persistence"

Next Phase 3E.3 — persistent duplicate detection and audit trail, including
replay handling, cross-process coordination, consent-use tracking and
interrupted run recovery policy. Phase 3E.4 — integration tests and
stabilization (including real local SQL persistence/rollback, FK cascades,
rowversion, concurrency, deletion failure/recovery and version alignment).

CR-06 model accuracy, semantic completeness and human verification remain open.
