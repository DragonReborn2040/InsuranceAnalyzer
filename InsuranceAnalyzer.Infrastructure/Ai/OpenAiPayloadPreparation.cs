using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InsuranceAnalyzer.Application.Ai;

namespace InsuranceAnalyzer.Infrastructure.Ai;

// Shared by preview and provider. The provider sends these exact strings, not
// a second independently constructed prompt. Configuration is captured per run.
public static class OpenAiPayloadPreparation
{
    internal const bool StoredOutput = false;
    internal const bool StrictSchema = true;
    internal const string SchemaName = PolicyExtractionPrompt.Version;
    internal sealed record Payload(AiPolicyExtractionRequest SafeRequest,
        AiOutboundPreview Preview);

    internal static Payload Build(AiPolicyExtractionRequest request, OpenAiOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AiExtractionContractValidator.ValidateRequest(request);
        if (!options.HasValidLimits() || !options.HasValidCostControls())
            throw new InvalidOperationException("Invalid AI execution settings.");
        if (request.Pages.Count > options.MaxPages)
            throw new AiExtractionException(AiFailureKind.RequestLimit);
        long rawBytes = 0;
        foreach (var page in request.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page.QualityStatus != "Missing") rawBytes += Encoding.UTF8.GetByteCount(page.Text);
            if (rawBytes > options.MaxPageDataBytes)
                throw new AiExtractionException(AiFailureKind.RequestLimit);
        }

        var safe = PolicyPrivacy.Redact(request);
        if (!safe.Pages.Any(p => p.QualityStatus != "Missing" &&
            p.Text.Replace("[REDACTED]", "", StringComparison.OrdinalIgnoreCase).Any(char.IsLetterOrDigit)))
            throw new AiExtractionException(AiFailureKind.RequestRejected);
        var data = PolicyExtractionPrompt.BuildUserContent(safe);
        if (Encoding.UTF8.GetByteCount(data) > options.MaxPageDataBytes)
            throw new AiExtractionException(AiFailureKind.RequestLimit);
        var schema = PolicyExtractionSchema.Create();
        var instructions = PolicyExtractionPrompt.Instructions;
        var estimatedInput = Encoding.UTF8.GetByteCount(data) + Encoding.UTF8.GetByteCount(schema) +
            Encoding.UTF8.GetByteCount(instructions) + 1024;
        var estimate = options.Pricing.Calculate(new(estimatedInput, options.MaxOutputTokens, 0,
            estimatedInput + options.MaxOutputTokens)) * (options.MaxRetries + 1);
        // Include source digest even when edits would be entirely masked. Include
        // model and every current execution control, without returning credentials.
        var fingerprint = ConfigurationFingerprint(options) + "." + Hash(JsonSerializer.Serialize(new
        {
            version = 1, request.DocumentId, request.SourceFingerprint,
            instructions, data, schema, schemaName = SchemaName,
            storedOutput = StoredOutput, strictSchema = StrictSchema
        }));
        cancellationToken.ThrowIfCancellationRequested();
        return new(safe, new AiOutboundPreview
        {
            Fingerprint = fingerprint, Model = options.Model ?? "",
            Instructions = instructions, PageData = data, Schema = schema,
            SchemaName = OpenAiPayloadPreparation.SchemaName, MaxOutputTokens = options.MaxOutputTokens,
            EstimatedMaximumUsd = estimate
        });
    }

    public static string ConfigurationFingerprint(OpenAiOptions options) =>
        Hash(JsonSerializer.Serialize(new
        {
            provider = "OpenAI", options.Model,
            credential = options.ApiKey is null ? null : Hash(options.ApiKey),
            options.AllowExternalAi, options.MaxRetries, options.TimeoutSeconds,
            options.MaxPages, options.MaxPageDataBytes, options.MaxResponseBytes,
            options.MaxOutputTokens, options.MaxRequestCostUsd,
            options.Pricing.InputUsdPerMillion, options.Pricing.CachedInputUsdPerMillion,
            options.Pricing.OutputUsdPerMillion
        }));

    internal static bool MatchesConfiguration(string fingerprint, OpenAiOptions options) =>
        fingerprint.StartsWith(ConfigurationFingerprint(options) + ".", StringComparison.Ordinal);

    // Computing a fingerprint does not grant authorization.
    public static string ComputeFingerprint(AiPolicyExtractionRequest request, OpenAiOptions options)
        => Build(request, options).Preview.Fingerprint;

    internal static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
