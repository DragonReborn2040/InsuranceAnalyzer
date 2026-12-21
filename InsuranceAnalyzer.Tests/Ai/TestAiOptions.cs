using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Tests.Ai;

internal static class TestAiOptions
{
    internal static OpenAiOptions Authorized() => new()
    {
        AllowExternalAi = true,
        MaxRequestCostUsd = 10,
        Pricing = new() { InputUsdPerMillion = 1, CachedInputUsdPerMillion = 0.5m, OutputUsdPerMillion = 2 }
    };
}

// Existing provider tests model an explicitly approved synthetic request. The
// production API no longer accepts a Boolean alone. Invalid limit tests retain
// a config-bound placeholder so they exercise the provider's real preflight.
internal sealed class TestAuthorizedProvider(
    InsuranceAnalyzer.Infrastructure.Ai.IOpenAiPolicyTransport transport, OpenAiOptions options)
{
    internal Task<AiPolicyExtractionResult> ExtractAsync(AiPolicyExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ExternalAiAuthorized && !cancellationToken.IsCancellationRequested)
        {
            string fingerprint;
            try
            {
                fingerprint = InsuranceAnalyzer.Infrastructure.Ai.OpenAiPayloadPreparation.ComputeFingerprint(request, options);
            }
            catch (AiExtractionException ex) when (ex.Kind == AiFailureKind.RequestLimit)
            {
                fingerprint = InsuranceAnalyzer.Infrastructure.Ai.OpenAiPayloadPreparation.ConfigurationFingerprint(options) + ".invalid-limit";
            }
            request = request with { AuthorizedFingerprint = fingerprint };
        }
        return new InsuranceAnalyzer.Infrastructure.Ai.OpenAiPolicyExtractionProvider(transport, options)
            .ExtractAsync(request, cancellationToken);
    }
}
