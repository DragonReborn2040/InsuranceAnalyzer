using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

internal static class TestAiOptions
{
    internal static OpenAiOptions Authorized() => new()
    {
        AllowExternalAi = true,
        MaxRequestCostUsd = 10,
        Pricing = new() { InputUsdPerMillion = 1, CachedInputUsdPerMillion = 0.5m, OutputUsdPerMillion = 2 }
    };
}
