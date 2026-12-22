namespace InsuranceAnalyzer.Core.Entities.Ai;

// Execution metadata only. No request text, credentials or raw provider response.
public sealed class AiExtractionRun
{
    public long Id { get; set; }
    public int PolicyDocumentId { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string? Model { get; set; }
    public string? PromptVersion { get; set; }
    public string? SourceFingerprint { get; set; }
    public string State { get; set; } = "Pending";
    public string? Outcome { get; set; }
    public string? Eligibility { get; set; }
    public string? FailureKind { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}
