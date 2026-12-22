using InsuranceAnalyzer.Application.Ai;
using Microsoft.Extensions.Options;
using InsuranceAnalyzer.Infrastructure.Persistence;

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
        => (await ExecuteGuardedAsync(documentId, authorization, null, cancellationToken)).Result;

    internal Task<AiPersistedExtractionResult> ExecutePersistedAsync(int documentId,
        AiPersistedAuthorization? authorization, IAiRunStore store, CancellationToken token)
        => ExecuteGuardedAsync(documentId,
            authorization is null ? null : new AiExtractionAuthorization(authorization.Fingerprint),
            new RunContext(store, authorization), token);

    private sealed class RunContext(IAiRunStore store, AiPersistedAuthorization? authorization)
    {
        internal IAiRunStore Store { get; } = store;
        internal AiPersistedAuthorization? Authorization { get; } = authorization;
        internal AiRunHandle? Handle { get; set; }
        internal AiUsageDiagnostics? Usage { get; set; }
        internal AiPersistedRefusalReason? RefusalReason { get; set; }
    }

    private async Task<AiPersistedExtractionResult> ExecuteGuardedAsync(int documentId,
        AiExtractionAuthorization? authorization, RunContext? context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!gate.TryEnter(documentId))
            return new(null, new(AiOrchestrationOutcome.AlreadyInProgress),
                context is null ? null : AiPersistedRefusalReason.DocumentBusy);
        try
        {
            AiOrchestrationResult result;
            try
            {
                result = await ExecuteCoreAsync(documentId, authorization, context, token);
                // Once terminal persistence starts, it wins over later caller
                // cancellation. Never retry a potentially committed operation.
                if (context?.Handle is not null) token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (context?.Handle is { } cancelled)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    await context.Store.CancelAsync(cancelled, context.Usage, cleanup.Token);
                }
                throw;
            }
            if (context?.Handle is not { } handle) return new(null, result, context?.RefusalReason);
            // Short, independent local transaction. No provider call happens in it.
            using var terminal = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var committed = await context.Store.CompleteAsync(handle, result, terminal.Token);
            return new(handle.Id, committed);
        }
        finally { gate.Exit(documentId); }
    }

    private async Task<AiOrchestrationResult> ExecuteCoreAsync(int documentId,
        AiExtractionAuthorization? authorization, RunContext? context, CancellationToken cancellationToken)
    {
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
            AiOutboundPreview? approvedPreview = null;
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
                approvedPreview = payload.Preview;
                request = request with { ExternalAiAuthorized = true, AuthorizedFingerprint = authorization.Fingerprint };
            }
            else return new(AiOrchestrationOutcome.Failed, eligibility, Failure: AiFailureKind.RequestRejected);

            if (context is not null)
            {
                var start = new AiRunStart(documentId, settings.Provider, approvedPreview?.Model,
                    approvedPreview is null ? null : PolicyExtractionPrompt.Version,
                    request.SourceFingerprint ?? "", input.Eligibility, context.Authorization,
                    approvedPreview?.EstimatedMaximumUsd);
                AiRunMapping.ValidateStart(start, DateTime.UtcNow);
                try { context.Handle = await context.Store.StartAsync(start, cancellationToken); }
                catch (AiAdmissionRejectedException rejected)
                {
                    context.RefusalReason = rejected.Reason;
                    return rejected.Reason switch
                    {
                        AiPersistedRefusalReason.DocumentBusy => new(AiOrchestrationOutcome.AlreadyInProgress, eligibility),
                        AiPersistedRefusalReason.ApprovalAlreadyConsumed => new(AiOrchestrationOutcome.AuthorizationRequired,
                            eligibility, Failure: AiFailureKind.AuthorizationRequired),
                        _ => new(AiOrchestrationOutcome.Failed, eligibility, Failure: AiFailureKind.RequestRejected)
                    };
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (AiExtractionException) { throw; }
                catch (AiPersistenceException) { throw; }
                catch (Exception) { throw new AiPersistenceException(null); }
                if (context.Handle is null)
                {
                    context.RefusalReason = AiPersistedRefusalReason.SourceChanged;
                    return new(AiOrchestrationOutcome.StalePreparation, eligibility, Failure: AiFailureKind.StalePreparation);
                }
                // The local transaction may have taken time. Refuse if consent
                // expired or the captured execution configuration is now stale.
                var current = AiExecutionProviderFactory.Capture(configuration.CurrentValue);
                if (!Enabled(current)) return new(AiOrchestrationOutcome.Disabled, eligibility);
                if (settings.Provider != current.Provider ||
                    approvedPreview is not null &&
                    !OpenAiPayloadPreparation.MatchesConfiguration(approvedPreview.Fingerprint, current.OpenAI))
                    return new(AiOrchestrationOutcome.StalePreparation, eligibility, Failure: AiFailureKind.StalePreparation);
                if (approvedPreview is not null && !AiRunMapping.ValidAuthorization(context.Authorization, DateTime.UtcNow))
                    return new(AiOrchestrationOutcome.AuthorizationRequired, eligibility, Failure: AiFailureKind.AuthorizationRequired);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var result = await providers.Create(settings).ExtractAsync(request, cancellationToken);
            usage = AiUsageValidation.Sanitize(result?.Usage);
            if (context is not null) context.Usage = usage;
            cancellationToken.ThrowIfCancellationRequested();
            if (!AiUsageValidation.IsValid(result?.Usage))
                return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.ContractViolation);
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
        catch (AiPersistenceException) { throw; }
        catch (AiExtractionException ex)
        {
            var diagnostics = ex.Usage ?? usage;
            usage = AiUsageValidation.Sanitize(diagnostics);
            if (context is not null) context.Usage = usage;
            cancellationToken.ThrowIfCancellationRequested();
            if (!AiUsageValidation.IsValid(diagnostics))
                return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.ContractViolation);
            return new(ex.Kind switch
            {
                AiFailureKind.AuthorizationRequired => AiOrchestrationOutcome.AuthorizationRequired,
                AiFailureKind.StalePreparation => AiOrchestrationOutcome.StalePreparation,
                _ => AiOrchestrationOutcome.Failed
            }, eligibility, Usage: usage, Failure: ex.Kind);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(AiOrchestrationOutcome.Failed, eligibility, Usage: usage, Failure: AiFailureKind.Unexpected);
        }
    }
}
