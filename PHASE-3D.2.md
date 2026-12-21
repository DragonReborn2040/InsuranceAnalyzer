# Phase 3D.2 — Controlled AI Extraction Orchestration

## Baseline and verification status

GitHub compare confirmed master is identical to
`4ca171f89540bc88d461f3f008999458d777d9f9` (0 ahead, 0 behind).
User-verified baseline: 141 tests, 140 passed, zero failed, one expected manual
OCR integration skip. Relevant source/test/configuration files were retrieved
from that exact commit through GitHub, and their Git blob hashes checked.
This patch has undergone source review and local Git apply/check verification;
the environment has no .NET SDK and cannot build or run the test suite.
Do not treat it as a verified build, and do not consider 3D.2 closed until
local automated tests and regression checks pass.

## Architecture and execution

Application adds IAiExtractionOrchestrator, output/preparation contracts,
AiExtractionAuthorization, AiOutboundPreview and standardized outcomes.
Infrastructure adds scoped orchestration, a singleton per-document execution
gate, a configuration-captured provider factory and a shared payload builder.
No existing UI or upload flow calls the orchestration service.

1. PrepareAsync(documentId) checks enablement, prepares eligible extracted pages
   and produces an external preview/fingerprint only for OpenAI. It does not
   create a provider, invoke a transport, or grant consent. Mock has no external
   preview.
2. A trusted local caller must explicitly authorize that exact preview, passing
   AiExtractionAuthorization(preview.Fingerprint) to ExecuteAsync. This must
   NEVER be constructed automatically from a new preview during execution.
   No production consent UI, endpoint or caller is added in this phase.
3. ExecuteAsync immediately acquires a document-ID gate or returns
   AlreadyInProgress. It reads the document again and verifies eligibility,
   identity, complete physical page numbering, usable text, and current settings.
   When an approved document disappears or is no longer eligible, return
   StalePreparation. Without an approval, return NotEligible.
4. Rebuild and check the fingerprint before creating an OpenAI provider. If
   external transmission is disallowed or AI disabled, return Disabled. If
   approval is absent, return AuthorizationRequired. If configuration,
   provider, source snapshot or outbound payload differs, refuse the call.
5. A fresh provider/transport uses the same captured model, retry policy, timeout,
   max output tokens and pricing controls. The provider independently rejects
   Boolean-only authorization, checks the fingerprint again using the strings
   actually sent, enforces limits/budget, and transmits only the authorized
   system instructions, masked page JSON and strict schema. The SDK constructs
   the wire envelope. Store=false, strict schema, and schema name are shared
   constants. The fingerprint is of the effective request semantics, not of
   SDK-generated HTTP headers or transport bytes.
6. Validate and normalize provider results independently. Failed results are
   discarded, including their untrusted issues. Return safe failure kinds and
   available numeric diagnostics. Cancellation from the caller propagates as
   OperationCanceledException, while OpenAI deadline expiry maps to Timeout.
   Always release the gate in finally.
7. Mock is explicitly identified by MockCompleted and its MOCK_ONLY issue.
   A valid mock NoFindings result remains a stub even on low-quality pages.

### Fingerprint and privacy

The deterministic fingerprint uses two SHA-256 digests (configuration and
payload), separated by a dot. The configuration portion binds provider, model,
credential digest, transmission grant, page/response/token limits, timeout,
retries, budget and pricing. The payload portion binds document ID, a local
source fingerprint, system instructions, actual masked page JSON, schema
content/name, strict mode and store setting. No API key or raw source text is
returned by these digests, and neither digest is transmitted. The SDK's default
endpoint is not a configurable setting in this phase.

The source fingerprint additionally hashes relevant metadata and the original
ordered extracted page records, including text later hidden by privacy masking.
The SQL Server document service now reads metadata and pages in one short
serializable transaction (read only). Existing public GetByIdAsync/GetPagesAsync
use the same query helpers and retain their behavior. Alternate reader stubs
without snapshot support recheck metadata after reading pages; that fallback
cannot promise transactional consistency. The transaction ends before provider
execution; no database lock is held during an external request. A deletion or
edit after the final read cannot change the approved in-memory payload, but this
does not guarantee the database remains unchanged until the API response.
Out-of-band changes to PDF files without re-extraction are not checked; this is
an extracted-text snapshot, not a PDF file checksum.

Preview contains masked text, so it remains potentially sensitive. Do not log or
persist it. The authorization is a trusted in-process explicit consent contract,
not a cryptographic user identity/session token. No external endpoint exists;
future UI must present the exact preview and obtain a genuine positive decision.
An identical approval can be used again for a later sequential execution in
this phase; one-time durable consent/use tracking and duplicate audit belong to
3E/3F. Do not transmit real insurance documents in this phase.

## Outcome contract

| Outcome | Meaning |
| --- | --- |
| Ready | Preparation complete; no extraction executed |
| Succeeded | Contract-valid findings; still unverified by a human |
| RequiresReview | Uncertain page/data quality or normalized provider review status |
| NoFindings | Eligible external extraction returned no findings on good input |
| MockCompleted | Synthetic contract stub; never an actual finding |
| Disabled | AI globally disabled or external transmission prohibited |
| NotEligible | Current document cannot be prepared |
| AuthorizationRequired | No explicit external approval |
| StalePreparation | Old approval does not match current eligible input/settings |
| AlreadyInProgress | Another request owns the process-local document gate |
| Failed | Invalid configuration/request, provider error or response/contract failure |

Cancellation propagates rather than becoming a misleading outcome. Failed
responses contain no policy extraction result. Response token usage is retained
for refusal, truncation, malformed/oversized response, contract violation and
provider-reported failure wherever valid data exists. Estimated maximum remains
distinct from usage-derived cost based on configured rates (not a billed invoice;
SDK retries may have unreported consumption). Unknown usage or reported cost
remains null rather than zero. Terminal SDK response failures return a safe
failure category with optional token usage instead of discarding it.

## Review findings and dispositions

| ID | Disposition |
| --- | --- |
| CR-04 | Addressed within one process/DI container: singleton per-document gate, release on all exits. Persistent/sequential duplicate detection and cross-process/restart coordination deferred to 3E. |
| CR-05 | Addressed for available response usage, including refusal/truncation and failures during schema/contract validation. Network/SDK failures without reported usage cannot supply it. |
| CR-08 | Addressed: explicit fingerprint authorization, configuration/source/payload binding. Authentic human consent and durable identity/expiry deferred to 3F/3E. |
| CR-09 | Addressed for SQL Server read consistency and extracted-text revalidation; no transaction across the external call; edits after snapshot and out-of-band PDF changes remain limitations. |
| CR-10 | Addressed: standardized outcomes, caller cancellation, safe failures and Mock-only semantics. |
| CR-11 | Addressed: shared final payload builder and transport constants; configuration captured for provider and client; provider checks digest immediately before transport. |
| CR-12 | Addressed: independent normalization and validation; failed results withheld; Mock NoFindings never presented as a real analysis. Semantic evidence verification remains in 3D.3. |
| CR-06 | Deferred: Phase 3C extraction quality verification, representative synthetic fixtures and human verification. |

Additional review observations:
- Singleton OpenAI transport previously retained startup model/settings; replaced
  with a provider factory that constructs a matching client per run.
- Earlier Boolean approval alone could authorize a low-level provider call.
  All OpenAI provider calls now need a fingerprint as well. Existing synthetic
  provider tests were adapted via a test-only wrapper to bind their approvals,
  preserving their original assertions and adding explicit bypass tests.
- External-transmission permission is now an execution gate (Disabled), rather
  than an options validation failure for otherwise valid OpenAI configuration.
  Other startup credential, model, pricing and limit validations are retained.
- The existing provider interface remains a trusted low-level test/infrastructure
  seam. Application features must use IAiExtractionOrchestrator, not call the
  provider or transport directly. Raw transport is no longer registered in DI.

## Files

New application: AiExtractionOrchestration.cs, IPolicyDocumentSnapshotReader.cs.
Modified application: AiExtractionContracts.cs, AiExtractionException.cs.
New infrastructure: AiExtractionOrchestrator.cs, AiExecutionGate.cs,
AiExecutionProviderFactory.cs, OpenAiPayloadPreparation.cs.
Modified infrastructure: AiInputPreparationService.cs, AiServiceRegistration.cs,
IOpenAiPolicyTransport.cs, OpenAiPolicyExtractionProvider.cs,
OpenAiPolicyTransport.cs, PolicyDocumentService.cs.
Tests: new AiExtractionOrchestratorTests.cs; added masked-edit source digest
test in AiInputPreparationTests.cs; adapted OpenAiCostPrivacyTests.cs,
OpenAiPolicyExtractionProviderTests.cs, OpenAiResilienceTests.cs and TestAiOptions.cs.
This document is included in the patch.

No package, DB schema, migration, appsettings, Blazor page, upload, OCR or
financial calculation changes. Default AI configuration remains disabled.

## Local application and verification

From a clean, up-to-date master working tree (PowerShell or Git Bash):

    git status --short
    git rev-parse --short HEAD
    git apply --check --whitespace=error-all /path/to/InsuranceAnalyzer_Phase3D.2.patch
    git apply /path/to/InsuranceAnalyzer_Phase3D.2.patch
    git diff --check
    git status --short
    dotnet build InsuranceAnalyzer.slnx
    dotnet test InsuranceAnalyzer.slnx --no-build
    dotnet test InsuranceAnalyzer.Tests/InsuranceAnalyzer.Tests.csproj --no-build --filter FullyQualifiedName~Ai

Use Visual Studio Test Explorer as an alternative. The original 140 passing
tests must still pass and the manual OCR integration test should remain skipped.
The added tests exercise synthetic consent and payload matching, source/settings
changes, missing/ineligible inputs, disabled configuration, Mock, valid response,
review/no findings/failure, diagnostics, provider-independent validation,
cancellation and cross-scope concurrency. No paid API test is required.

Manual regression (AI disabled):
- Launch existing Blazor app; open policy list and existing policy details.
- Add/edit a test policy; verify policy grid behaves as before.
- Upload a synthetic PDF containing selectable text, and then a scanned test PDF.
- Confirm existing PDF/OCR pipeline and diagnostic page counts/status/text.
- Confirm download, document details and deletion work as before.
- Confirm no new UI, outbound request, database schema change or migration.
- Keep real policy documents local; do not enable paid/live execution.

Commit only after verification:

    git add InsuranceAnalyzer.Application InsuranceAnalyzer.Infrastructure InsuranceAnalyzer.Tests PHASE-3D.2.md
    git commit -m "Implement Phase 3D.2 controlled AI extraction orchestration"

Next: Phase 3D.3 — Extraction Quality Verification and Orchestration Validation.
Then 3E persistence/audit, 3F preview/consent/human verification UI, and 3G final
stabilization, error handling and cost management.
