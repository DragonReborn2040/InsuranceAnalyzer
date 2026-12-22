namespace InsuranceAnalyzer.Core.Entities.Ai;

// Local advisory quality flag, not a provider issue or a human verification decision.
public sealed class AiQualityReviewFlag
{
    public long ResultId { get; set; }
    public int Ordinal { get; set; }
    public string Code { get; set; } = string.Empty;
    public string FieldPath { get; set; } = string.Empty;
    public string PageNumbersJson { get; set; } = string.Empty;
}
