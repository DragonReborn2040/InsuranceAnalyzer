namespace InsuranceAnalyzer.Core.Entities.Ai;

// Index into the proposal's source list. Physical page numbers refer to the captured snapshot, not mutable OCR page rows.
public sealed class AiSourceEvidence
{
    public long ResultId { get; set; }
    public string FieldPath { get; set; } = string.Empty;
    public int SourceOrdinal { get; set; }
    public int PageNumber { get; set; }
}
