using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Wire contract deliberately excludes document ID and provider; those are assigned locally.
public sealed record PolicyExtractionPayload(
    AiExtractionStatus Status,
    AiField<string> PolicyNumber,
    AiField<string> InsurerName,
    AiField<int?> PolicyTermYears,
    IReadOnlyList<AiBenefit> Benefits,
    IReadOnlyList<AiSurrenderValue> SurrenderValues,
    IReadOnlyList<AiPolicyClause> Clauses,
    IReadOnlyList<AiExtractionIssue> Issues,
    AiField<string> ProductName,
    AiField<DateOnly?> CommencementDate,
    AiField<DateOnly?> MaturityDate,
    AiField<decimal?> PremiumAmount,
    AiField<string> PremiumFrequency,
    AiField<int?> PremiumPaymentTermYears,
    AiField<decimal?> SumAssured,
    AiField<string> Currency);
