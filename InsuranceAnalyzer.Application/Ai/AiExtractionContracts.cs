namespace InsuranceAnalyzer.Application.Ai;

public enum AiExtractionStatus { Completed, NeedsReview, NoFindings, Failed }
public enum AiValueStatus { Extracted, Missing, Ambiguous, Conflicting }
public enum AiGuaranteeType { Guaranteed, NonGuaranteed, Unspecified }
public enum AiEligibilityType { Unspecified, Unconditional, Conditional }
public enum AiBenefitType { Surrender, GuaranteedSurrender, SpecialSurrender, Maturity, Survival, Bonus, Rider, Other }
public enum AiIssueSeverity { Information, Warning, Error }
public enum AiSurrenderValueType
{
    Unspecified,
    GuaranteedSurrenderValue,
    SpecialSurrenderValue,
    Other
}

// Page numbers are one-based physical PDF page numbers, not text offsets.
public sealed record AiSourceReference(int PageNumber, string? Excerpt = null);
public sealed record AiExtractionPage(int PageNumber, string Text, string QualityStatus, string ExtractionSource);
public sealed record AiPolicyExtractionRequest(int DocumentId, IReadOnlyList<AiExtractionPage> Pages, bool ExternalAiAuthorized = false,
    string? SourceFingerprint = null, string? AuthorizedFingerprint = null);

// Confidence is an optional provider-assigned indicator, never a verified probability.
public sealed record AiAlternative<T>(T Value, IReadOnlyList<AiSourceReference> Sources);

public sealed record AiField<T>(
    T? Value,
    AiValueStatus Status,
    decimal? Confidence = null,
    IReadOnlyList<AiSourceReference>? Sources = null,
    IReadOnlyList<AiAlternative<T>>? Alternatives = null);

public sealed record AiBenefit(
    AiField<AiBenefitType?> Type,
    AiField<AiGuaranteeType?> Guarantee,
    AiField<decimal?> Amount,
    AiField<int?> PolicyYear,
    AiField<string> Description,
    AiField<string>? Currency = null,
    AiField<AiEligibilityType?>? Eligibility = null,
    AiField<string>? EligibilityConditions = null,
    AiField<decimal?>? Percentage = null,
    AiField<string>? CalculationBasis = null,
    AiField<string>? CalculationRule = null,
    AiField<string>? PaymentTiming = null,
    AiField<string>? ApplicablePolicyYears = null,
    AiField<string>? AdjustmentRule = null);

// A surrender value is intentionally not assumed to be a guaranteed value.
public sealed record AiSurrenderValue(
    AiField<int?> PolicyYear,
    AiField<decimal?> Amount,
    AiField<AiGuaranteeType?> Guarantee,
    AiField<string> Conditions,
    AiField<string>? Currency = null,
    AiField<AiEligibilityType?>? Eligibility = null,
    AiField<decimal?>? SurrenderFactorPercent = null,
    AiField<AiSurrenderValueType?>? Type = null,
    AiField<string>? CalculationBasis = null,
    AiField<string>? CalculationRule = null,
    AiField<string>? AdjustmentRule = null);

public sealed record AiPolicyClause(
    AiField<string> Category,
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
    IReadOnlyList<AiExtractionIssue> Issues,
    AiField<string>? ProductName = null,
    AiField<DateOnly?>? CommencementDate = null,
    AiField<DateOnly?>? MaturityDate = null,
    AiField<decimal?>? PremiumAmount = null,
    AiField<string>? PremiumFrequency = null,
    AiField<int?>? PremiumPaymentTermYears = null,
    AiField<decimal?>? SumAssured = null,
    AiField<string>? Currency = null, AiUsageDiagnostics? Usage = null);
