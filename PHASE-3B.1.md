# Phase 3B.1 — AI foundation

Baseline: master d2891b8. No database migration, UI, OCR or upload pipeline modifications.

- Evidence excerpts are required for extracted values and checked against whitespace-normalized page text. Missing/unusable pages cannot substantiate an extracted value. Excerpt matching does not establish that a financial interpretation is correct.
- Conflicting alternatives carry their own evidence; guarantees and eligibility are independent; currency is never inferred as INR. Additional optional policy fields and surrender factors are available; survival and bonus are represented by benefit types.
- Official OpenAI .NET SDK is pinned to 2.9.0. Provider selection is explicit and disabled by default. OpenAI client creation is local; extraction intentionally refuses to execute until Phase 3B.2.
- Configuration validation occurs at startup with AI enabled. No credentials are required when disabled or using Mock.

## Local validation (PowerShell, solution root)

    dotnet restore
    dotnet build --no-restore
    dotnet test --no-build

To test configuration locally, using existing Web user secrets:

    dotnet user-secrets set "AiExtraction:OpenAI:ApiKey" "<your-api-key>" --project InsuranceAnalyzer.Web
    dotnet user-secrets set "AiExtraction:OpenAI:Model" "<your-model>" --project InsuranceAnalyzer.Web
    dotnet user-secrets set "AiExtraction:Provider" "OpenAI" --project InsuranceAnalyzer.Web
    dotnet user-secrets set "AiExtraction:Enabled" "true" --project InsuranceAnalyzer.Web

Do not commit keys or send real policy data. Restore disabled default after configuration checks:

    dotnet user-secrets set "AiExtraction:Enabled" "false" --project InsuranceAnalyzer.Web

The existing UI should behave identically in both configurations. Real requests, prompt/schema construction and semantic evidence interpretation belong to later subphases.

Phase 3B.1 was verified locally: 76 passed, 0 failed, 1 known manual OCR test skipped (77 total).
