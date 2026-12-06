# Phase 3D.1 — Document eligibility and AI input preparation

Baseline: 6d215fa191aabd50dcd68bb8642f96fcec3c8e7d.
Verified prior baseline: 124 passed, one expected manual OCR skip.

Phase 3C is closed for implementation; outstanding prompt evaluation and semantic
evidence verification are assigned to Phase 3D.3. No separate Phase 3B.4 is needed.

## Preparation

IAiInputPreparationService is registered scoped. It reads document metadata and
physical page DTOs through IPolicyDocumentService. It does not invoke AI, grant
consent, modify stored text, write database records, or change upload/UI behavior.

Completed, CompletedHybrid and PartiallyCompleted are eligible for evaluation.
Other statuses are rejected before page retrieval. Require positive PageCount,
exactly one record for each physical page, matching document IDs and accepted
quality statuses. Missing or blank/unusable pages are retained with empty text
and Missing quality. A document without usable text after masking is rejected.
Uncertain source or partial completion conservatively marks usable Good pages
NeedsReview. Changed text is marked NeedsReview.

Known policy number and policyholder name are masked locally with escaped,
case-insensitive matching, including whitespace-separated/wrapped names. Existing
pattern masking remains active. No original identifier values, filename or
combined document text are passed into the prepared request. Remaining evidence
must refer to literal unmasked text; original OCR/PDF pages remain in SQL Server.
PaddleOcr source now uses the canonical enum spelling; legacy PaddleOCR maps to it.

The preparation result reports eligibility and page counts; any prepared request
has ExternalAiAuthorized=false. No preview or request returned here constitutes
permission to submit. Phase 3D.2 must bind consent to the exact prepared payload
and revalidate eligibility; real documents must not be sent until human privacy
review is available. The two reads are not an atomic database snapshot; later
orchestration must handle document deletion/change before submission.

Masking remains best-effort: OCR substitutions, other personal information,
unlabelled details and joined identifiers may escape detection. Label masking may
remove adjacent financial text. Do not use AI output as verified financial data.
No chunking or silent truncation is introduced; existing provider limits apply
before a future transport call.

## Current configuration (supersedes historical 3B.1 setup)

Keep AiExtraction:Enabled=false by default; Mock does not require credentials.
For future explicitly authorized synthetic live testing only, the existing
OpenAI settings require ApiKey (local user secrets), Model, AllowExternalAi=true,
MaxRequestCostUsd > 0, and valid InputUsdPerMillion, CachedInputUsdPerMillion and
OutputUsdPerMillion under AiExtraction:OpenAI:Pricing. Prices must correspond to
the configured model. ExternalAiAuthorized must separately be granted for the
specific request; do not set it automatically. See PHASE-3B.3C.md for limits.

## Roadmap / review items

- 3D.1: CR-01 source correction, CR-02 known identifier masking,
  CR-03 eligibility/preparation, CR-07 current documentation.
- 3D.2: invocation, concurrency, approval binding and usage on failures.
- 3D.3: outstanding Phase 3C quality verification, synthetic fixtures and optional
  authorized synthetic live test.
- 3E: persistence, audit, duplicate run identity and cost history.
- 3F: human privacy preview and verification UI.
- 3G: end-to-end stabilization and regression.

Run dotnet build InsuranceAnalyzer.slnx and dotnet test InsuranceAnalyzer.slnx.
No live API calls, schema migration or UI modifications are required.
