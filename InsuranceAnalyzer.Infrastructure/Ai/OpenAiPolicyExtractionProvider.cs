using System.Text;
using System.ClientModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class OpenAiPolicyExtractionProvider(IOpenAiPolicyTransport transport, OpenAiOptions? options = null)
    : IAiPolicyExtractionProvider
{
    private readonly OpenAiOptions limits = options ?? new();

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
        AiExtractionContractValidator.ValidateRequest(request);
        if (!limits.HasValidLimits())
            throw new InvalidOperationException("Invalid AI extraction limits.");
        if (request.Pages.Count > limits.MaxPages)
            throw new AiExtractionException(AiFailureKind.RequestLimit);
        long rawBytes = 0;
        foreach (var page in request.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page.QualityStatus != "Missing") rawBytes += Encoding.UTF8.GetByteCount(page.Text);
            if (rawBytes > limits.MaxPageDataBytes)
                throw new AiExtractionException(AiFailureKind.RequestLimit);
        }
        var pageData = PolicyExtractionPrompt.BuildUserContent(request);
        if (Encoding.UTF8.GetByteCount(pageData) > limits.MaxPageDataBytes)
            throw new AiExtractionException(AiFailureKind.RequestLimit);
        var schema = PolicyExtractionSchema.Create();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(limits.TimeoutSeconds));
        string json;
        try
        {
            json = await transport.CompleteAsync(PolicyExtractionPrompt.Instructions, pageData,
                schema, deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw new AiExtractionException(AiFailureKind.Timeout);
        }
        catch (ClientResultException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) throw new AiExtractionException(AiFailureKind.Timeout);
            throw new AiExtractionException(ex.Status switch
            {
                401 or 403 => AiFailureKind.Authentication,
                429 => AiFailureKind.RateLimited,
                408 => AiFailureKind.Timeout,
                >= 500 => AiFailureKind.ServiceUnavailable,
                <= 0 => AiFailureKind.Network,
                _ => AiFailureKind.RequestRejected
            }, ex.Status > 0 ? ex.Status : null);
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new AiExtractionException(deadline.IsCancellationRequested
                ? AiFailureKind.Timeout : AiFailureKind.Network);
        }
        catch (AiExtractionException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) throw new AiExtractionException(AiFailureKind.Timeout);
            throw;
        }
        catch (JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > limits.MaxResponseBytes)
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        PolicyExtractionPayload p;
        try
        {
            PolicyExtractionSchema.Validate(json, schema);
            p = JsonSerializer.Deserialize<PolicyExtractionPayload>(json, JsonOptions)
                ?? throw new JsonException("Empty extraction response.");
        }
        catch (JsonException)
        {
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        }
        var result = new AiPolicyExtractionResult(request.DocumentId, "OpenAI", p.Status,
            p.PolicyNumber, p.InsurerName, p.PolicyTermYears, p.Benefits, p.SurrenderValues,
            p.Clauses, p.Issues, p.ProductName, p.CommencementDate, p.MaturityDate,
            p.PremiumAmount, p.PremiumFrequency, p.PremiumPaymentTermYears, p.SumAssured, p.Currency);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return AiExtractionContractValidator.ValidateAndNormalize(request, result);
        }
        catch (InvalidOperationException)
        {
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        }
    }
}
