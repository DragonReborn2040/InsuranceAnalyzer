# Phase 3B.3C — Usage, cost and privacy

Baseline: eb241a4bae3534626489963949ef21006eb6a357.

OpenAI remains disabled by default. No live calls, UI, database, PDF or OCR changes.
To enable in a future caller, configure the model and API key locally, explicitly
set AllowExternalAi=true, supply all three USD-per-million prices for that model,
and set a positive MaxRequestCostUsd. Every extraction request additionally requires
ExternalAiAuthorized=true following informed authorization. Mock is unchanged.
Do not set that flag automatically at upload time.

The estimate uses UTF-8 byte counts of masked page JSON, prompt and schema, plus
1,024 tokens of framing allowance, maximum output tokens and all permitted retry
attempts. It treats input as uncached. This is intentionally conservative but is
not a tokenizer, provider-enforced hard cap, or account-wide budget. Configure
prices for the selected deployment/model and update when charges change.
Reported usage is for the returned completion only; failed attempts may incur
unreported charges. Missing usage remains null; absent cache detail is priced as
uncached. No persistent usage history is created.

Local regex masking removes common labelled identifiers and Indian PAN/Aadhaar,
email and mobile patterns. Unstructured names, multiline addresses, OCR errors
and other identifiers can evade masking; inspect the outgoing data before any
real use. Redaction can remove adjacent financial text on the same line. No
reidentification map is sent or persisted. Physical page numbers survive.
Evidence is checked against both masked and original text; redaction markers
are not valid extracted values or excerpts. A completed result from modified
pages requires review. SDK stored output is explicitly disabled; this does not
guarantee zero retention by the service. Do not enable payload logging or
telemetry that captures prompts, responses or credentials.

Review findings incorporated: retry-aware estimated cost, missing usage metadata,
lack of explicit authorization, raw page text transmission and unchecked
extraction-source metadata. Safe diagnostics contain numeric usage and cost only.
No API price defaults are invented. Existing numeric HTTP failure categories remain.

Verification: dotnet test InsuranceAnalyzer.slnx on a .NET 10 workstation.
Tests use simulated transport only. Run the existing UI smoke checks before commit.
