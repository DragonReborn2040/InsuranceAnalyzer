using System.Text.Json;
using System.Text.Json.Serialization;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Persistence;

// Version 1 is deliberately independent of the OpenAI wire schema and prompt.
// Pure serialization only: no provider calls, EF writes or authorization.
// The caller must supply a contract-validated, normalized external result.
internal static class AiProposalJson
{
    internal const int ContractVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        // Default PascalCase matches the Phase 3D.3 field paths.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal static string Encode(AiPolicyExtractionResult result)
    {
        EnsureProposal(result);
        return JsonSerializer.Serialize(result with { Usage = null }, Options);
    }

    internal static AiPolicyExtractionResult Decode(int version, string json)
    {
        if (version != ContractVersion)
            throw new NotSupportedException("Unknown AI proposal contract version.");

        var result = JsonSerializer.Deserialize<AiPolicyExtractionResult>(json, Options)
            ?? throw new InvalidOperationException("AI proposal is missing.");
        EnsureProposal(result);
        if (result.Usage is not null)
            throw new InvalidOperationException("Usage must be stored separately.");
        return result;
    }

    // Index the canonical proposal without duplicating its sensitive excerpts.
    // Paths and source ordinals locate the exact source, including alternatives
    // and provider issues. No FK to an OCR page row: those can be replaced.
    internal static IReadOnlyList<AiEvidenceLocation> EvidenceLocations(
        AiPolicyExtractionResult result)
    {
        using var document = JsonDocument.Parse(Encode(result));
        var locations = new List<AiEvidenceLocation>();
        Visit(document.RootElement, "");
        return locations.AsReadOnly();

        void Visit(JsonElement element, string path)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == "Sources")
                    {
                        int ordinal = 0;
                        foreach (var source in property.Value.EnumerateArray())
                        {
                            int page = source.GetProperty("PageNumber").GetInt32();
                            if (page <= 0 || path.Length is 0 or > 256)
                                throw new InvalidOperationException("Invalid AI evidence location.");
                            locations.Add(new(path, ordinal++, page));
                        }
                    }
                    else
                    {
                        Visit(property.Value, path.Length == 0
                            ? property.Name : $"{path}.{property.Name}");
                    }
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (var item in element.EnumerateArray())
                    Visit(item, $"{path}[{index++}]");
            }
        }
    }

    private static void EnsureProposal(AiPolicyExtractionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.DocumentId <= 0 || result.Provider != "OpenAI" ||
            result.Status is not (AiExtractionStatus.Completed or
                AiExtractionStatus.NeedsReview or AiExtractionStatus.NoFindings))
            throw new InvalidOperationException("Only external AI proposals can be serialized.");
    }
}

internal sealed record AiEvidenceLocation(string FieldPath, int SourceOrdinal, int PageNumber);
