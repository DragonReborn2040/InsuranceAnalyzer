# Phase 3B.2 — structured extraction

Baseline: fae2423 (master). This change completes the classification contract updates, including the missing surrender type property, evidence-backed clause category, and updated validator/tests. Percentage, basis, formula, timing, year applicability and adjustment rules are extracted as evidence-backed facts rather than executed.

The OpenAI transport uses the existing official SDK and Chat Completions strict structured output. It is lazily registered as a singleton and the provider remains scoped. The configured model must support strict JSON schema. The prompt and schema share the version name policy_extraction_v1. All wire fields are required; missing field values use null with Missing status and empty arrays. Document ID and provider are set locally, never trusted from the model. JSON shape is validated locally before mapping; existing contract checks reject fabricated excerpts. Any non-Good page conservatively marks the successful result NeedsReview.

The system message and page JSON are separate. Missing page text is omitted; physical page numbers are preserved. Prompt injection instructions in pages are not trusted. No tools are provided to the model. No automatic extraction, persistence, UI, OCR or database changes have been introduced. Default AI configuration remains disabled.

## Verification

Run dotnet restore, dotnet build --no-restore, dotnet test --no-build.
The new tests use an in-memory transport; no API key or live requests are needed. Existing 77 tests plus 9 new cases yield a target of 85 passed, 1 skipped, 0 failed (86 total). This is a target, not a measured result.

Phase 3B.3 will address stronger financial/status validation, limits, failure taxonomy, token usage, and semantic evidence checks. Live API testing remains Phase 3B.4. Do not send real policy data until reviewing privacy, account/model configuration and request limits.
