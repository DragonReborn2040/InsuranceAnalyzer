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
        if (!limits.AllowExternalAi || !request.ExternalAiAuthorized)
            throw new AiExtractionException(AiFailureKind.AuthorizationRequired);
        if (!limits.HasValidCostControls())
            throw new InvalidOperationException("Invalid AI cost controls.");
        var safeRequest = PolicyPrivacy.Redact(request);
        var pageData = PolicyExtractionPrompt.BuildUserContent(safeRequest);
        if (Encoding.UTF8.GetByteCount(pageData) > limits.MaxPageDataBytes)
            throw new AiExtractionException(AiFailureKind.RequestLimit);
        var schema = PolicyExtractionSchema.Create();
        // Conservative byte-based estimate including schema, instructions and framing.
        var estimatedInput = Encoding.UTF8.GetByteCount(pageData) +
            Encoding.UTF8.GetByteCount(schema) +
            Encoding.UTF8.GetByteCount(PolicyExtractionPrompt.Instructions) + 1024;
        var estimate = limits.Pricing.Calculate(new(estimatedInput, limits.MaxOutputTokens, 0,
            estimatedInput + limits.MaxOutputTokens)) * (limits.MaxRetries + 1);
        if (estimate > limits.MaxRequestCostUsd!.Value)
            throw new AiExtractionException(AiFailureKind.BudgetExceeded);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(limits.TimeoutSeconds));
        OpenAiTransportResult response;
        try
        {
            response = await transport.CompleteAsync(PolicyExtractionPrompt.Instructions, pageData,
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
        var json = response.Json;
        if (response.Usage is { IsValid: false })
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        var diagnostics = new AiUsageDiagnostics(response.Usage, estimate,
            response.Usage is null ? null : limits.Pricing.Calculate(response.Usage));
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
            p.PremiumAmount, p.PremiumFrequency, p.PremiumPaymentTermYears, p.SumAssured, p.Currency, diagnostics);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var normalized = AiExtractionContractValidator.ValidateAndNormalize(safeRequest, result);
            // Redacted excerpts are not literal source evidence. Do not publish them.
            if (JsonSerializer.Serialize(p, JsonOptions).Contains("[REDACTED]", StringComparison.OrdinalIgnoreCase))
                throw new AiExtractionException(AiFailureKind.ContractViolation);
            // Also verify remaining excerpts against original pages.
            normalized = AiExtractionContractValidator.ValidateAndNormalize(request, normalized);
            return safeRequest.Pages.Zip(request.Pages).Any(pair => pair.First.Text != pair.Second.Text &&
                pair.Second.QualityStatus != "Missing") && normalized.Status == AiExtractionStatus.Completed
                ? normalized with { Status = AiExtractionStatus.NeedsReview }
                : normalized;
        }
        catch (InvalidOperationException)
        {
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        }
    }
}
