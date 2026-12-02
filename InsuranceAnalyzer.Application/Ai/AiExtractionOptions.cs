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
}
