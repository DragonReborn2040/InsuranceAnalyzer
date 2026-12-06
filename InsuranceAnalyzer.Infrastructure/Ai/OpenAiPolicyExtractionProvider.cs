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
        var errors = AiExtractionContractValidator.ValidateResult(request, result);
        if (errors.Count != 0)
            throw new InvalidOperationException("OpenAI extraction contract validation failed.");
        // Conservative: any non-good input page means the extraction needs human review,
        // even when the model did not cite it.
        if (result.Status != AiExtractionStatus.Failed &&
            request.Pages.Any(page => page.QualityStatus != "Good"))
            result = result with { Status = AiExtractionStatus.NeedsReview };
        return result;
    }
}
