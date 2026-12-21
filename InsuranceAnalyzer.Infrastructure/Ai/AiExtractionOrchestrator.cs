using InsuranceAnalyzer.Application.Ai;
using Microsoft.Extensions.Options;

namespace InsuranceAnalyzer.Infrastructure.Ai;

public sealed class AiExtractionOrchestrator(
    IAiInputPreparationService preparation,
    IOptionsMonitor<AiExtractionOptions> configuration,
    IAiExecutionProviderFactory providers,
    AiExecutionGate gate) : IAiExtractionOrchestrator
{
    private static bool Eligible(AiInputPreparationResult value) =>
        (value.Eligibility is AiInputEligibility.Ready or AiInputEligibility.ReadyWithReview) &&
        value.Request is not null;

    private static bool Enabled(AiExtractionOptions settings) =>
        settings.Enabled && (settings.Provider != "OpenAI" || settings.OpenAI.AllowExternalAi);

    private static AiPolicyExtractionRequest Snapshot(AiInputPreparationResult input, int documentId)
    {
        var request = input.Request!;
        AiExtractionContractValidator.ValidateRequest(request);
        if (request.DocumentId != documentId ||
            !request.Pages.Select(p => p.PageNumber).OrderBy(n => n)
                .SequenceEqual(Enumerable.Range(1, request.Pages.Count)) ||
            !request.Pages.Any(p => p.QualityStatus != "Missing" &&
                p.Text.Replace("[REDACTED]", "", StringComparison.OrdinalIgnoreCase).Any(char.IsLetterOrDigit)))
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        return request with { Pages = Array.AsReadOnly(request.Pages.ToArray()),
            ExternalAiAuthorized = false, AuthorizedFingerprint = null };
    }

    public async Task<AiOrchestrationPreparation> PrepareAsync(int documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var settings = AiExecutionProviderFactory.Capture(configuration.CurrentValue);
            if (!Enabled(settings)) return new(AiOrchestrationOutcome.Disabled);
            var input = await preparation.PrepareAsync(documentId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!Eligible(input)) return new(AiOrchestrationOutcome.NotEligible, input.Eligibility);
            var request = Snapshot(input, documentId);
            if (settings.Provider == "Mock") return new(AiOrchestrationOutcome.Ready, input.Eligibility);
            if (settings.Provider != "OpenAI") return new(AiOrchestrationOutcome.Failed, Failure: AiFailureKind.RequestRejected);
            var preview = OpenAiPayloadPreparation.Build(request, settings.OpenAI, cancellationToken).Preview;
            if (preview.EstimatedMaximumUsd > settings.OpenAI.MaxRequestCostUsd!.Value)
                return new(AiOrchestrationOutcome.Failed, input.Eligibility, Failure: AiFailureKind.BudgetExceeded);
            return new(AiOrchestrationOutcome.Ready, input.Eligibility, preview);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (AiExtractionException ex) { cancellationToken.ThrowIfCancellationRequested(); return new(AiOrchestrationOutcome.Failed, Failure: ex.Kind); }
        catch (Exception) { cancellationToken.ThrowIfCancellationRequested(); return new(AiOrchestrationOutcome.Failed, Failure: AiFailureKind.Unexpected); }
    }

    public async Task<AiOrchestrationResult> ExecuteAsync(int documentId,
        AiExtractionAuthorization? authorization = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!gate.TryEnter(documentId)) return new(AiOrchestrationOutcome.AlreadyInProgress);
        AiInputEligibility? eligibility = null;
        AiUsageDiagnostics? usage = null;
        try
        {
            var settings = AiExecutionProviderFactory.Capture(configuration.CurrentValue);
            if (!Enabled(settings)) return new(AiOrchestrationOutcome.Disabled);
            var input = await preparation.PrepareAsync(documentId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            eligibility = input.Eligibility;
            if (!Eligible(input)) return new(authorization is null
                ? AiOrchestrationOutcome.NotEligible : AiOrchestrationOutcome.StalePreparation, eligibility);
            var request = Snapshot(input, documentId);
            // Refresh configuration after the asynchronous document read, then
            // use this exact private snapshot for both fingerprint and transport.
            settings = AiExecutionProviderFactory.Capture(configuration.CurrentValue);
            if (!Enabled(settings)) return new(AiOrchestrationOutcome.Disabled, eligibility);
            if (settings.Provider == "Mock")
            {
                if (authorization is not null) return new(AiOrchestrationOutcome.StalePreparation, eligibility);
            }
            else if (settings.Provider == "OpenAI")
            {
                if (string.IsNullOrWhiteSpace(authorization?.Fingerprint))
                    return new(AiOrchestrationOutcome.AuthorizationRequired, eligibility);
                if (!OpenAiPayloadPreparation.MatchesConfiguration(authorization.Fingerprint, settings.OpenAI))
                    return new(AiOrchestrationOutcome.StalePreparation, eligibility);
                OpenAiPayloadPreparation.Payload payload;
                try { payload = OpenAiPayloadPreparation.Build(request, settings.OpenAI, cancellationToken); }
                catch (AiExtractionException ex) when (ex.Kind == AiFailureKind.RequestLimit)
                {
                    // An approved input fit the same limits; the new one does not.
                    return new(AiOrchestrationOutcome.StalePreparation, eligibility);
                }
                if (!string.Equals(payload.Preview.Fingerprint, authorization.Fingerprint, StringComparison.Ordinal))
                    return new(AiOrchestrationOutcome.StalePreparation, eligibility);
                if (payload.Preview.EstimatedMaximumUsd > settings.OpenAI.MaxRequestCostUsd!.Value)
                    return new(AiOrchestrationOutcome.Failed, eligibility, Failure: AiFailureKind.BudgetExceeded);
                request = request with { ExternalAiAuthorized = true, AuthorizedFingerprint = authorization.Fingerprint };
            }
            else return new(AiOrchestrationOutcome.Failed, eligibility, Failure: AiFailureKind.RequestRejected);

            cancellationToken.ThrowIfCancellationRequested();
            var result = await providers.Create(settings).ExtractAsync(request, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            usage = result?.Usage;
            if (usage is { } diagnostics &&
                (diagnostics.Usage is { IsValid: false } || diagnostics.EstimatedMaximumUsd < 0 ||
                 diagnostics.ReportedCostUsd is < 0 ||
                 diagnostics.Usage is null && diagnostics.ReportedCostUsd is not null))
            {
                usage = diagnostics.EstimatedMaximumUsd >= 0
                    ? new AiUsageDiagnostics(null, diagnostics.EstimatedMaximumUsd, null) : null;
                return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.ContractViolation);
            }
            if (result is null || result.Provider != settings.Provider)
                return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.ContractViolation);
            AiPolicyExtractionResult normalized;
            try
            {
                normalized = AiExtractionContractValidator.ValidateAndNormalize(
                    settings.Provider == "OpenAI" ? PolicyPrivacy.Redact(request) : request, result);
            }
            catch (InvalidOperationException)
            {
                return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.ContractViolation);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (settings.Provider == "Mock")
            {
                // Validate the stub but never upgrade its no-findings status to a
                // real extraction or expose purported findings from a fake provider.
                if (result.Status != AiExtractionStatus.NoFindings || result.Usage is not null ||
                    !result.Issues.Any(i => i.Code == "MOCK_ONLY"))
                    return new(AiOrchestrationOutcome.Failed, eligibility, Failure: AiFailureKind.ContractViolation);
                return new(AiOrchestrationOutcome.MockCompleted, eligibility, result);
            }
            if (normalized.Status == AiExtractionStatus.Failed)
                return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.ProviderReportedFailure);
            var qualityFlags = AiExtractionQualityReview.Assess(normalized, cancellationToken);
            if (eligibility == AiInputEligibility.ReadyWithReview || qualityFlags.Count != 0)
                normalized = normalized with { Status = AiExtractionStatus.NeedsReview };
            var outcome = normalized.Status switch
            {
                AiExtractionStatus.Completed => AiOrchestrationOutcome.Succeeded,
                AiExtractionStatus.NeedsReview => AiOrchestrationOutcome.RequiresReview,
                AiExtractionStatus.NoFindings => AiOrchestrationOutcome.NoFindings,
                _ => AiOrchestrationOutcome.Failed
            };
            return new(outcome, eligibility, normalized, usage, QualityReviewFlags: qualityFlags);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (AiExtractionException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(ex.Kind switch
            {
                AiFailureKind.AuthorizationRequired => AiOrchestrationOutcome.AuthorizationRequired,
                AiFailureKind.StalePreparation => AiOrchestrationOutcome.StalePreparation,
                _ => AiOrchestrationOutcome.Failed
            }, eligibility, Usage: ex.Usage ?? usage, Failure: ex.Kind);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.Unexpected);
        }
        finally { gate.Exit(documentId); }
    }
}
