namespace InsuranceAnalyzer.Application.Ai;

public sealed record AiTokenUsage(int InputTokens, int OutputTokens, int? CachedInputTokens, int TotalTokens)
{
    public bool IsValid => InputTokens >= 0 && OutputTokens >= 0 &&
        (CachedInputTokens is null || CachedInputTokens >= 0 && CachedInputTokens <= InputTokens) &&
        TotalTokens == (long)InputTokens + OutputTokens;
}

public sealed class AiModelPricing
{
    public decimal? InputUsdPerMillion { get; set; }
    public decimal? CachedInputUsdPerMillion { get; set; }
    public decimal? OutputUsdPerMillion { get; set; }
    public bool IsValid => InputUsdPerMillion is >= 0 and <= 1000000 &&
        CachedInputUsdPerMillion is >= 0 && CachedInputUsdPerMillion <= InputUsdPerMillion &&
        OutputUsdPerMillion is >= 0 and <= 1000000;

    public decimal Calculate(AiTokenUsage usage)
    {
        if (!IsValid || !usage.IsValid) throw new AiExtractionException(AiFailureKind.InvalidResponse);
        var cached = usage.CachedInputTokens ?? 0;
        return ((usage.InputTokens - cached) * InputUsdPerMillion!.Value +
            cached * CachedInputUsdPerMillion!.Value +
            usage.OutputTokens * OutputUsdPerMillion!.Value) / 1_000_000m;
    }
}

public sealed record AiUsageDiagnostics(AiTokenUsage? Usage, decimal EstimatedMaximumUsd, decimal? ReportedCostUsd);
