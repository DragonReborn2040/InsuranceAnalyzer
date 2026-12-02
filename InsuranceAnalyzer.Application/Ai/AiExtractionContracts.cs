namespace InsuranceAnalyzer.Application.Ai;

public enum AiExtractionStatus { Completed, NeedsReview, NoFindings, Failed }
public enum AiValueStatus { Extracted, Missing, Ambiguous, Conflicting }
public enum AiGuaranteeType { Guaranteed, NonGuaranteed, Conditional, Unspecified }
public enum AiBenefitType { Surrender, GuaranteedSurrender, SpecialSurrender, Maturity, Survival, Bonus, Rider, Other }
public enum AiIssueSeverity { Information, Warning, Error }

// Page numbers are one-based physical PDF page numbers, not text offsets.
public sealed record AiSourceReference(int PageNumber, string? Excerpt = null);
public sealed record AiExtractionPage(int PageNumber, string Text, string QualityStatus, string ExtractionSource);
public sealed record AiPolicyExtractionRequest(int DocumentId, IReadOnlyList<AiExtractionPage> Pages);

// Confidence is an optional provider-assigned indicator, never a verified probability.
public sealed record AiField<T>(
    T? Value,
    AiValueStatus Status,
    decimal? Confidence = null,
    IReadOnlyList<AiSourceReference>? Sources = null,
    IReadOnlyList<T>? Alternatives = null);

public sealed record AiBenefit(
    AiBenefitType Type,
    AiGuaranteeType Guarantee,
    AiField<decimal?> Amount,
    AiField<int?> PolicyYear,
    AiField<string> Description,
    string CurrencyCode = "INR");

// A surrender value is intentionally not assumed to be a guaranteed value.
public sealed record AiSurrenderValue(
    AiField<int?> PolicyYear,
    AiField<decimal?> Amount,
    AiGuaranteeType Guarantee,
    AiField<string> Conditions,
    string CurrencyCode = "INR");

public sealed record AiPolicyClause(
    string Category,
    AiField<string> Text);

public sealed record AiExtractionIssue(
    string Code,
    string Message,
    AiIssueSeverity Severity,
    IReadOnlyList<AiSourceReference>? Sources = null);

public sealed record AiPolicyExtractionResult(
    int DocumentId,
    string Provider,
    AiExtractionStatus Status,
    AiField<string> PolicyNumber,
    AiField<string> InsurerName,
    AiField<int?> PolicyTermYears,
    IReadOnlyList<AiBenefit> Benefits,
    IReadOnlyList<AiSurrenderValue> SurrenderValues,
    IReadOnlyList<AiPolicyClause> Clauses,
    IReadOnlyList<AiExtractionIssue> Issues);
