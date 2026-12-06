using System.Text.Json;
using System.Text.Json.Serialization;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class OpenAiPolicyExtractionProvider(IOpenAiPolicyTransport transport)
    : IAiPolicyExtractionProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public async Task<AiPolicyExtractionResult> ExtractAsync(
        AiPolicyExtractionRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pageData = PolicyExtractionPrompt.BuildUserContent(request);
        var schema = PolicyExtractionSchema.Create();
        var json = await transport.CompleteAsync(PolicyExtractionPrompt.Instructions, pageData,
            schema, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        PolicyExtractionSchema.Validate(json, schema);
        var p = JsonSerializer.Deserialize<PolicyExtractionPayload>(json, JsonOptions)
            ?? throw new JsonException("Empty extraction response.");
        var result = new AiPolicyExtractionResult(request.DocumentId, "OpenAI", p.Status,
            p.PolicyNumber, p.InsurerName, p.PolicyTermYears, p.Benefits, p.SurrenderValues,
            p.Clauses, p.Issues, p.ProductName, p.CommencementDate, p.MaturityDate,
            p.PremiumAmount, p.PremiumFrequency, p.PremiumPaymentTermYears, p.SumAssured, p.Currency);
        return AiExtractionContractValidator.ValidateAndNormalize(request, result);
    }
}
