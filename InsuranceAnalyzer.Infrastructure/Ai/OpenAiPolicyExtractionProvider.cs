using System.Text;
using System.ClientModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class OpenAiPolicyExtractionProvider(IOpenAiPolicyTransport transport, OpenAiOptions? options = null)
    : IAiPolicyExtractionProvider
{
    private readonly OpenAiOptions limits = AiExecutionProviderFactory.Capture(
        new AiExtractionOptions { OpenAI = options ?? new() }).OpenAI;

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
        request = request with { Pages = Array.AsReadOnly(request.Pages.ToArray()) };
        if (!limits.AllowExternalAi || !request.ExternalAiAuthorized ||
            string.IsNullOrEmpty(request.AuthorizedFingerprint))
            throw new AiExtractionException(AiFailureKind.AuthorizationRequired);
        if (!OpenAiPayloadPreparation.MatchesConfiguration(request.AuthorizedFingerprint, limits))
            throw new AiExtractionException(AiFailureKind.StalePreparation);
        var payload = OpenAiPayloadPreparation.Build(request, limits, cancellationToken);
        var preview = payload.Preview;
        if (!string.Equals(request.AuthorizedFingerprint, preview.Fingerprint, StringComparison.Ordinal))
            throw new AiExtractionException(AiFailureKind.StalePreparation);
        var safeRequest = payload.SafeRequest;
        var schema = preview.Schema;
        var estimate = preview.EstimatedMaximumUsd;
        if (estimate > limits.MaxRequestCostUsd!.Value)
            throw new AiExtractionException(AiFailureKind.BudgetExceeded);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(limits.TimeoutSeconds));
        OpenAiTransportResult response;
        try
        {
            response = await transport.CompleteAsync(preview.Instructions, preview.PageData,
                preview.Schema, deadline.Token);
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
        catch (AiExtractionException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) throw new AiExtractionException(AiFailureKind.Timeout, usage: ex.Usage);
            throw;
        }
        catch (JsonException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (response is null)
            throw new AiExtractionException(AiFailureKind.InvalidResponse);
        var validUsage = response.Usage is { IsValid: true } ? response.Usage : null;
        var diagnostics = new AiUsageDiagnostics(validUsage, estimate,
            validUsage is null ? null : limits.Pricing.Calculate(validUsage));
        if (deadline.IsCancellationRequested)
            throw new AiExtractionException(AiFailureKind.Timeout, usage: diagnostics);
        if (response.Usage is { IsValid: false })
            throw new AiExtractionException(AiFailureKind.InvalidResponse, usage: diagnostics);
        if (response.Failure is { } failure)
            throw new AiExtractionException(failure, usage: diagnostics);
        var json = response.Json;
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > limits.MaxResponseBytes)
            throw new AiExtractionException(AiFailureKind.InvalidResponse, usage: diagnostics);
        PolicyExtractionPayload p;
        try
        {
            PolicyExtractionSchema.Validate(json, schema);
            p = JsonSerializer.Deserialize<PolicyExtractionPayload>(json, JsonOptions)
                ?? throw new JsonException("Empty extraction response.");
        }
        catch (JsonException)
        {
            throw new AiExtractionException(AiFailureKind.InvalidResponse, usage: diagnostics);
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
            throw new AiExtractionException(AiFailureKind.ContractViolation, usage: diagnostics);
        }
    }
}
