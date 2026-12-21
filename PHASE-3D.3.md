# Phase 3D.3 — Extraction Quality Verification and Orchestration Validation

## Baseline and verification status

GitHub master was identical to e2731a62aa07f5042857aa851f3dc86649cefc59
when reviewed. The user's locally verified baseline is 186 tests:
185 passed, zero failed, one expected manual OCR integration skip. Relevant
files from the previous patch were checked against their committed Git blob
hashes. This patch changes only AI application/infrastructure code and tests;
no .NET SDK is available in the patch-generation environment. Git apply,
reverse-apply and whitespace checks are performed against the verified source
files. Build and test execution remain to be verified locally.

This phase implements a conservative evidence review screen, a versioned
prompt refinement, fictional gold-labelled fixtures and deterministic
orchestration validation. Simulated transport responses test the pipeline;
they do not measure a live model's extraction precision, recall, robustness
or completeness.

## Review observations and implementation

| Finding | Resolution / status |
| --- | --- |
| CR-06 (Phase 3C verification) | Offline contract/evidence review, fixture-based quality and orchestration regression, acceptance rubric implemented. Actual model performance and human semantic verification remain outstanding. |
| CR-12 (provider-independent validation) | Common validator now rejects redaction markers in values, alternatives, excerpts and issue text. Independent advisory quality review added to the orchestrator. |
| New QV-01: a literal excerpt can contain a different amount or qualifier | Local numeric, date, text, classification and rule checks can downgrade Completed to NeedsReview while preserving the proposed findings, evidence and usage. |
| New QV-02: omission is not detected by contract validation | Explicit gold fixture assertions test completeness expectations; an omission regression documents that the local screen cannot establish document completeness. |
| New QV-03: table context / units may be lost | Prompt v3 asks for row/column/unit evidence, explicit qualifiers and literal conditions/formulas. Numeric review distinguishes percentages, years, and currency-labelled amounts and flags multi-currency-number excerpts conservatively. |
| New QV-04: untrusted document instructions may be confused with system content | Synthetic hostile text remains JSON page data; privacy masking and structured output checks are exercised. This is not proof that a live model resists prompt injection. |
| CR-04 / CR-08 / CR-09 / CR-11 | Retain Phase 3D.2 authorization binding, process-local locking and extracted-text snapshot guarantees. Persistence/replay/durable consent and lifecycle limitations remain in 3E/3F. |

## Architecture

Existing orchestration sequence remains:

  eligible snapshot -> explicit fingerprint approval -> provider -> wire and
  contract validation -> provider-independent normalization -> advisory evidence
  review -> standardized outcome

Application adds AiExtractionQualityReview.cs, AiQualityReviewCode and
AiQualityReviewFlag. AiOrchestrationResult now has an optional
QualityReviewFlags list. The list is populated for successful external-provider
responses (empty when no additional local warning is found); null for mock,
failed, disabled and other non-extraction outcomes. The flag contains only a
fixed code, field path and ordered physical page numbers, not the extracted
value, raw excerpt or provider error. The list is kept separate from AI-supplied
Issues, so provider-authored claims are not mistaken for local diagnostics.

The reviewer is a pure, provider-independent screen, called only after
validation of the result against the actual prepared/masked request. It does
not silently change a value, fill a missing field, calculate a payout, discard
an alternative, or resolve a conflict. Flagged results are downgraded to
NeedsReview / RequiresReview. Existing NeedsReview status is preserved; Mock
retains MockCompleted without running the review screen. Failed contract or
wire results are still withheld; valid usage diagnostics are retained.
Caller-requested cancellation propagates.

The existing low-level provider remains a trusted infrastructure/testing seam.
Application features should use IAiExtractionOrchestrator for quality flags.

## Evidence review rules

| Code | Trigger examples |
| --- | --- |
| LiteralValueNotSupported | A currency amount does not occur as a numeric token in its cited excerpt; an amount actually corresponds to a percentage or a year; a currency-marked amount is ambiguous among several currency amounts; an identity or currency string has no direct literal occurrence. |
| PercentageNotSupported | A claimed percentage does not appear with an explicit percent sign/word; 0.3 is substituted for 30%. |
| DateNotClearlySupported | No direct ISO date occurrence. Numeric local-date or prose-date formats conservatively require review rather than automatic conversion. |
| ClassificationNotSupported | Guaranteed vs non-guaranteed, GSV vs SSV, benefit type, or conditional vs unconditional label lacks lexical support or contains competing qualifiers. |
| RuleTextNotDirectlySupported | A condition, factor basis, calculation rule, timing, adjustment or clause text is not directly supported by a cited excerpt. |
| EmptyFinding | An empty benefit, surrender or clause record is present. |

Alternatives are checked against their own source references. Text checks
normalize whitespace and compare case-insensitively at word boundaries.
Number checks use invariant decimal parsing with common Western and Indian
comma grouping, explicit percent/currency/year markers, and bounded regex
matching. The reviewer does not convert lakh/crore, resolve dates written in
natural language, infer currency from a symbol, interpret all languages, infer
guarantees from product type, or evaluate formulas. Those cases can produce
conservative false positives (manual review), and a number/keyword appearing
in the same excerpt can still be semantically unrelated (false negatives).
It does not prove that row, column, denomination, scale, year or context
is correct. Descriptive and clause-category summaries are not treated as
literal fact matches. No score is presented as a probability.

Contract validation still rejects nonexistent pages, missing-page references,
invented quotations, invalid enum/property shape and negative values. A
redaction marker is never valid source evidence, including through alternate
provider implementations. No raw provider errors or sensitive content are
included in quality flags.

## Prompt and fingerprint

PolicyExtractionPrompt.Version changes from policy_extraction_v2 to
policy_extraction_v3. The JSON response contract/schema shape is unchanged.
The prompt explicitly requires contextual table evidence, units, qualified and
separate GSV/SSV, distinction between illustration assumptions and guarantees,
literal rules when possible, and no computed amounts. Existing payload
fingerprinting binds both prompt content and schema name, so an old approval
cannot authorize a new prompt. No model/configuration changes, SDK upgrades,
or external calls are introduced. AI remains disabled by default.

## Fictional fixture and gold labels

SyntheticPolicyFixtures.cs defines deterministic synthetic text, expected
structured response and variants. No real policy, customer or insurer data is
used. Gold assertions in SyntheticPolicyOrchestrationTests.cs are independent
expected field values and counts. The primary fixture contains two physical
pages, with a third untrusted page in the privacy/injection variant.

| Gold label | Expected |
| --- | --- |
| Identity | Example Life / Synthetic Endowment; policy number Missing |
| Policy term / premium term | 12 / 5 years |
| Annual premium / currency | INR 100000 / INR |
| Sum assured | INR 1000000 |
| Dates | 2025-01-01 and 2037-01-01 |
| Survival benefit | Year 3, INR 35000, guaranteed, after third premium |
| Maturity benefit | INR 600000 guaranteed |
| Illustration maturity | INR 800000 non-guaranteed; not a contractual guarantee |
| GSV | Year 5, INR 250000, guaranteed; conditional on five premiums, 30% factor of eligible premiums |
| SSV | Year 5, INR 310000, non-guaranteed; missing factor |
| Adjustment | Deduct previously paid survival benefits where applicable; never infer whether benefits were paid |
| Evidence | Physical page 1 for schedule, page 2 for benefits/rules; no citation of a missing page |

Variants cover altered values with real quotes, swapped type/guarantee labels,
fraction vs percentage, reversed adjustment, conflicting alternatives, ambiguous
date, formula-only case without a printed amount, missing page, fabricated or
wrong-page evidence, no findings, omission, untrusted instruction text and
masked identifiers, malformed wire payload, and cross-document approval.

## Acceptance criteria

### Local technical acceptance (this phase)
- All existing 185 passing tests continue to pass without modifying them.
- All 70 new xUnit test cases pass (46 evidence/contract tests and 24 synthetic
  orchestration tests); projected total 256, 255 passed, one expected skip,
  zero failures. This is a test-count projection, not an executed result.
- Valid gold fixture maps all explicit expected facts and preserves source
  pages, types, conditions and uncertainty.
- Unsupported literals/classifications require review; no value is replaced
  or calculated.
- Fabricated/wrong/missing-page evidence and malformed wire results fail closed
  and retain available usage diagnostics.
- Stale/different-document approval prevents external execution. Mock stays
  local. Untrusted page text is not moved to the system instructions.
- Redacted identifiers are absent from outbound fixture page data, and markers
  are rejected as evidence.
- Existing upload, OCR, diagnostics, policy and download/delete behavior is
  unchanged; no new UI, automatic extraction, database migration or paid call.

### Model extraction quality acceptance (not yet verified)
For a genuinely generated candidate response against each synthetic fixture,
compare it independently to the gold labels, including every expected
material fact, page/quotation, amount/unit/year, type, guarantee, formula,
condition, timing and adjustment. Count false positives, false negatives,
wrong values/classifications, invalid or misleading citations, and unexpected
review flags separately. Missing data must remain Missing; uncertain data must
stay Ambiguous/Conflicting without selected values. A correct result should
have no invented monetary facts, guarantee misclassification, omitted material
clauses, or misleading source citations. Review conditional or nonliteral
evidence manually; local lexical checks cannot replace this. Record provider,
model, prompt version, fixture revision and date when a separately authorized
synthetic model evaluation is performed. Do not claim precision or recall
from canned outputs. No live execution is necessary for the current patch.

For actual insurance documents, human verification of every material value,
condition, source and privacy preview is required before treating output as
usable policy information. CR-06 remains partly open for actual model
evaluation and Phase 3F human verification. Phase 3E may persist extraction
and quality diagnostics, but must not persist them as verified findings nor
enable automatic transmission.

## Files

New:
- InsuranceAnalyzer.Application/Ai/AiExtractionQualityReview.cs
- InsuranceAnalyzer.Tests/Ai/AiExtractionQualityReviewTests.cs
- InsuranceAnalyzer.Tests/Ai/SyntheticPolicyFixtures.cs
- InsuranceAnalyzer.Tests/Ai/SyntheticPolicyOrchestrationTests.cs
- PHASE-3D.3.md

Modified:
- InsuranceAnalyzer.Application/Ai/AiExtractionContractValidator.cs
- InsuranceAnalyzer.Application/Ai/AiExtractionOrchestration.cs
- InsuranceAnalyzer.Infrastructure/Ai/AiExtractionOrchestrator.cs
- InsuranceAnalyzer.Infrastructure/Ai/PolicyExtractionPrompt.cs

No package, EF migration, appsettings, document processing, UI or financial
calculation changes. The Phase 3D.2 restrictions and settings remain in force.

## Apply and test locally

From a clean master repository at e2731a6:

    git status --short
    git rev-parse --short HEAD
    git apply --check --whitespace=error-all /path/to/InsuranceAnalyzer_Phase3D.3.patch
    git apply /path/to/InsuranceAnalyzer_Phase3D.3.patch
    git diff --check
    git status --short
    dotnet build InsuranceAnalyzer.slnx
    dotnet test InsuranceAnalyzer.slnx --no-build
    dotnet test InsuranceAnalyzer.Tests/InsuranceAnalyzer.Tests.csproj --no-build --filter FullyQualifiedName~Ai

The AI-only filter is optional; run the full suite before committing.

Manual regression with AI disabled:
- Open policy grid and existing policy details; add/edit a synthetic policy.
- Upload a text-based test PDF and a scanned test PDF.
- Confirm existing hybrid extraction and diagnostics: physical pages, status,
  text, quality, warnings, download and deletion.
- Verify no new AI UI, no automatic AI execution or outgoing request; no
  database migration is needed. Keep all real documents local.
- Review the added quality tests in Visual Studio Test Explorer.

Commit only after successful local verification:

    git add InsuranceAnalyzer.Application InsuranceAnalyzer.Infrastructure InsuranceAnalyzer.Tests PHASE-3D.3.md
    git commit -m "Implement Phase 3D.3 extraction quality review and synthetic orchestration validation"

Next: Phase 3E — AI Extraction Result Persistence and Audit Trail. Carry
quality flags, provenance and review state into the persistence design, protect
sensitive source and result data, and preserve the distinction between
AI-proposed and human-verified findings.
