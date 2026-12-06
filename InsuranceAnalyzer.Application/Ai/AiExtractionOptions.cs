namespace InsuranceAnalyzer.Application.Ai;

public sealed class AiExtractionOptions
{
    public const string SectionName = "AiExtraction";
    public bool Enabled { get; set; } = false;
    public string Provider { get; set; } = "Mock";
    public OpenAiOptions OpenAI { get; set; } = new();
}

public sealed class OpenAiOptions
{
    // Populate locally using User Secrets. Never commit a real API key.
    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    public bool AllowExternalAi { get; set; }
    public decimal? MaxRequestCostUsd { get; set; }
    public AiModelPricing Pricing { get; set; } = new();
    public bool HasValidCostControls() => MaxRequestCostUsd is > 0 and <= 1000000 &&
        Pricing is not null && Pricing.IsValid;

    public int MaxRetries { get; set; } = 2;
    public int TimeoutSeconds { get; set; } = 120;
    public int MaxPages { get; set; } = 100;
    public int MaxPageDataBytes { get; set; } = 512_000;
    public int MaxResponseBytes { get; set; } = 1_000_000;
    public int MaxOutputTokens { get; set; } = 16_000;

    public bool HasValidLimits() =>
        MaxRetries is >= 0 and <= 3 &&
        TimeoutSeconds is >= 1 and <= 600 &&
        MaxPages is >= 1 and <= 500 &&
        MaxPageDataBytes is >= 1 and <= 2_000_000 &&
        MaxResponseBytes is >= 1 and <= 4_000_000 &&
        MaxOutputTokens is >= 1 and <= 32_000;
}
