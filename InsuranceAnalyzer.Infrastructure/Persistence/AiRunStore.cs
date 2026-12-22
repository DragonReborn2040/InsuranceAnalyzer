using System.Data;
using System.Text.Json;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Core.Entities.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using InsuranceAnalyzer.Infrastructure.Documents;
using Microsoft.EntityFrameworkCore;
using AuthorizationRow = InsuranceAnalyzer.Core.Entities.Ai.AiExtractionAuthorization;
using ResultRow = InsuranceAnalyzer.Core.Entities.Ai.AiExtractionResult;
using FlagRow = InsuranceAnalyzer.Core.Entities.Ai.AiQualityReviewFlag;

namespace InsuranceAnalyzer.Infrastructure.Persistence;

// Internal trusted seam. Neither the request nor the approval fingerprint
// is copied to an entity except for their one-way digests.
internal sealed record AiRunStart(int DocumentId, string Provider, string? Model,
    string? PromptVersion, string SourceFingerprint, AiInputEligibility Eligibility,
    AiPersistedAuthorization? Authorization, decimal? Estimate);

internal sealed record AiRunHandle(long Id, int DocumentId, string Provider,
    string SourceFingerprint, byte[] RowVersion);

internal interface IAiRunStore
{
    Task<AiRunHandle?> StartAsync(AiRunStart start, CancellationToken token);
    Task<AiOrchestrationResult> CompleteAsync(AiRunHandle handle,
        AiOrchestrationResult result, CancellationToken token);
    Task CancelAsync(AiRunHandle handle, AiUsageDiagnostics? usage, CancellationToken token);
}

internal static class AiRunMapping
{
    internal static bool IsDigest(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    internal static bool ValidAuthorization(AiPersistedAuthorization? approval, DateTime now)
        => approval is not null && approval.ApprovalId != Guid.Empty &&
           approval.Fingerprint is { Length: 129 } &&
           approval.Fingerprint[64] == '.' &&
           IsDigest(approval.Fingerprint[..64]) && IsDigest(approval.Fingerprint[65..]) &&
           ValidLabel(approval.AuthorizedBy, 200) && ValidLabel(approval.ConsentVersion, 100) &&
           approval.AuthorizedUtc.Kind == DateTimeKind.Utc &&
           approval.ExpiresUtc.Kind == DateTimeKind.Utc &&
           approval.AuthorizedUtc <= now && approval.ExpiresUtc > now &&
           approval.ExpiresUtc > approval.AuthorizedUtc;

    private static bool ValidLabel(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum &&
        value == value.Trim() && !value.Any(char.IsControl);

    internal static void ValidateStart(AiRunStart start, DateTime now)
    {
        if (start.DocumentId <= 0 || !IsDigest(start.SourceFingerprint) ||
            start.Eligibility is not (AiInputEligibility.Ready or AiInputEligibility.ReadyWithReview))
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        if (start.Provider == "OpenAI")
        {
            if (!ValidAuthorization(start.Authorization, now))
                throw new AiExtractionException(AiFailureKind.AuthorizationRequired);
            if (!ValidLabel(start.Model, 200) || !ValidLabel(start.PromptVersion, 100) ||
                start.Estimate is not decimal estimate ||
                !AiUsageValidation.IsValid(new(null, estimate, null)))
                throw new AiExtractionException(AiFailureKind.ContractViolation);
        }
        else if (start.Provider != "Mock" || start.Authorization is not null ||
                 start.Model is not null || start.PromptVersion is not null || start.Estimate is not null)
            throw new AiExtractionException(AiFailureKind.ContractViolation);
    }

    internal static AuthorizationRow Authorization(long runId, AiPersistedAuthorization approval) => new()
    {
        RunId = runId, ApprovedFingerprintHash = OpenAiPayloadPreparation.Hash(approval.Fingerprint),
        AuthorizedBy = approval.AuthorizedBy, ConsentVersion = approval.ConsentVersion,
        AuthorizedUtc = approval.AuthorizedUtc, ExpiresUtc = approval.ExpiresUtc
    };

    internal static void ApplyUsage(AiUsageDiagnostic row, AiUsageDiagnostics? diagnostics)
    {
        // The initial maximum estimate was computed from the exact approved
        // preview; never overwrite it with an untrusted provider diagnostic.
        var valid = AiUsageValidation.Sanitize(diagnostics);
        row.InputTokens = valid?.Usage?.InputTokens;
        row.OutputTokens = valid?.Usage?.OutputTokens;
        row.CachedInputTokens = valid?.Usage?.CachedInputTokens;
        row.TotalTokens = valid?.Usage?.TotalTokens;
        row.ReportedCostUsd = valid?.ReportedCostUsd;
    }

    internal static (ResultRow? Proposal, IReadOnlyList<AiSourceEvidence> Evidence, IReadOnlyList<FlagRow> Flags)
        Proposal(AiRunHandle handle, AiOrchestrationResult result, AiPolicyExtractionRequest current)
    {
        var expected = result.Outcome switch
        {
            AiOrchestrationOutcome.Succeeded => AiExtractionStatus.Completed,
            AiOrchestrationOutcome.RequiresReview => AiExtractionStatus.NeedsReview,
            AiOrchestrationOutcome.NoFindings => AiExtractionStatus.NoFindings,
            _ => (AiExtractionStatus?)null
        };
        if (expected is null) return (null, [], []);
        if (handle.Provider != "OpenAI" || result.Result is not { } proposal ||
            result.QualityReviewFlags is null || proposal.Status != expected ||
            proposal.DocumentId != handle.DocumentId || proposal.Provider != handle.Provider ||
            current.DocumentId != handle.DocumentId ||
            current.SourceFingerprint != handle.SourceFingerprint || result.Failure is not null)
            throw new AiExtractionException(AiFailureKind.ContractViolation);

        // Revalidate the exact normalized contract against the current, identical
        // prepared snapshot, not a live provider or raw OCR text.
        var normalized = AiExtractionContractValidator.ValidateAndNormalize(PolicyPrivacy.Redact(current), proposal);
        if (normalized.Status != proposal.Status)
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        var pages = current.Pages.Where(p => p.QualityStatus != "Missing" &&
            !string.IsNullOrWhiteSpace(p.Text)).Select(p => p.PageNumber).ToHashSet();
        var evidence = AiProposalJson.EvidenceLocations(proposal).Select(e => new AiSourceEvidence
        {
            ResultId = handle.Id, FieldPath = e.FieldPath, SourceOrdinal = e.SourceOrdinal, PageNumber = e.PageNumber
        }).ToArray();
        if (evidence.Any(e => !pages.Contains(e.PageNumber)))
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        var flags = result.QualityReviewFlags.Select((flag, index) =>
        {
            if (flag is null || !Enum.IsDefined(flag.Code) || !ValidLabel(flag.FieldPath, 256) ||
                flag.PageNumbers is null || flag.PageNumbers.Any(p => !pages.Contains(p)))
                throw new AiExtractionException(AiFailureKind.ContractViolation);
            return new FlagRow
            {
                ResultId = handle.Id, Ordinal = index, Code = flag.Code.ToString(),
                FieldPath = flag.FieldPath,
                PageNumbersJson = JsonSerializer.Serialize(flag.PageNumbers.Distinct().OrderBy(x => x))
            };
        }).ToArray();
        if (flags.Length > 0 && expected != AiExtractionStatus.NeedsReview)
            throw new AiExtractionException(AiFailureKind.ContractViolation);
        return (new ResultRow
        {
            RunId = handle.Id, ExtractionStatus = proposal.Status.ToString(),
            ContractVersion = AiProposalJson.ContractVersion,
            ProposalJson = AiProposalJson.Encode(proposal), QualityReviewPerformed = true
        }, evidence, flags);
    }
}

internal sealed class AiRunStore(IDbContextFactory<InsuranceAnalyzerDbContext> factory) : IAiRunStore
{
    public async Task<AiRunHandle?> StartAsync(AiRunStart start, CancellationToken token)
    {
        long? id = null;
        try
        {
            AiRunMapping.ValidateStart(start, DateTime.UtcNow);
            await using var db = await factory.CreateDbContextAsync(token);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            if (!await AiDatabaseLock.TryAcquireAsync(db, AiDatabaseLock.DocumentResource(start.DocumentId), 0, token))
                throw new AiAdmissionRejectedException(AiPersistedRefusalReason.DocumentBusy);
            // Lock ordering is document, then approval; the approval lock protects
            // the globally unique tombstone even across different documents.
            var approvalHash = start.Authorization is { } authorization
                ? AiDurability.ApprovalHash(authorization.ApprovalId) : null;
            if (approvalHash is not null &&
                !await AiDatabaseLock.TryAcquireAsync(db, AiDatabaseLock.ApprovalResource(approvalHash), 0, token))
                throw new AiAdmissionRejectedException(AiPersistedRefusalReason.DocumentBusy);
            var current = await ReadCurrentAsync(db, start.DocumentId, token);
            if (current?.SourceFingerprint != start.SourceFingerprint)
            {
                db.AuditLogs.Add(AiAudit.Create(AiAuditAction.AdmissionSourceChanged, start.DocumentId));
                await db.SaveChangesAsync(token);
                await tx.CommitAsync(token);
                return null;
            }
            var active = await db.AiExtractionRuns.AnyAsync(r =>
                r.PolicyDocumentId == start.DocumentId && r.State == "Running", token);
            var consumed = approvalHash is not null && await db.AiAuthorizationConsumptions.AnyAsync(
                a => a.ApprovalHash == approvalHash, token);
            var duplicate = await db.AiExtractionRuns.AnyAsync(r =>
                r.PolicyDocumentId == start.DocumentId && r.Provider == start.Provider &&
                r.Model == start.Model && r.PromptVersion == start.PromptVersion &&
                r.SourceFingerprint == start.SourceFingerprint, token);
            var refusal = AiDurability.Admission(active, consumed, duplicate,
                start.Authorization?.AllowReextraction == true);
            if (refusal is { } reason)
            {
                var action = reason switch
                {
                    AiPersistedRefusalReason.DocumentBusy => AiAuditAction.AdmissionBusy,
                    AiPersistedRefusalReason.ApprovalAlreadyConsumed => AiAuditAction.AdmissionReplay,
                    _ => AiAuditAction.AdmissionDuplicate
                };
                db.AuditLogs.Add(AiAudit.Create(action, start.DocumentId));
                await db.SaveChangesAsync(token);
                await tx.CommitAsync(token);
                throw new AiAdmissionRejectedException(reason);
            }
            var now = DateTime.UtcNow;
            AiRunMapping.ValidateStart(start, now);
            var run = new AiExtractionRun
            {
                PolicyDocumentId = start.DocumentId, Provider = start.Provider,
                Model = start.Model, PromptVersion = start.PromptVersion,
                SourceFingerprint = start.SourceFingerprint, Eligibility = start.Eligibility.ToString(),
                State = "Running", CreatedUtc = now, StartedUtc = now
            };
            db.AiExtractionRuns.Add(run);
            await db.SaveChangesAsync(token);
            id = run.Id;
            if (start.Authorization is { } approval)
            {
                db.AiExtractionAuthorizations.Add(AiRunMapping.Authorization(run.Id, approval));
                db.AiAuthorizationConsumptions.Add(AiDurability.Consume(run.Id, approval, now));
                db.AuditLogs.Add(AiAudit.Create(AiAuditAction.ApprovalConsumed, start.DocumentId, run.Id));
            }
            db.AuditLogs.Add(AiAudit.Create(duplicate ? AiAuditAction.ReextractionStarted : AiAuditAction.RunStarted,
                start.DocumentId, run.Id));
            if (start.Estimate is decimal estimate)
                db.AiUsageDiagnostics.Add(new() { RunId = run.Id, EstimatedMaximumUsd = estimate });
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return new(run.Id, run.PolicyDocumentId, run.Provider, start.SourceFingerprint, run.RowVersion.ToArray());
        }
        catch (AiAdmissionRejectedException) { throw; }
        catch (AiExtractionException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested && id is null) { throw; }
        catch (Exception) { throw new AiPersistenceException(id); }
    }

    public async Task<AiOrchestrationResult> CompleteAsync(AiRunHandle handle,
        AiOrchestrationResult result, CancellationToken token)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(token);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            if (!await AiDatabaseLock.TryAcquireAsync(db, AiDatabaseLock.DocumentResource(handle.DocumentId), 5000, token))
                throw new AiPersistenceException(handle.Id);
            var run = await LoadRunningAsync(db, handle, token);
            var current = await ReadCurrentAsync(db, handle.DocumentId, token);
            if (current?.SourceFingerprint != handle.SourceFingerprint)
                result = new(AiOrchestrationOutcome.StalePreparation, result.Eligibility,
                    Usage: result.Usage, Failure: AiFailureKind.StalePreparation);
            else
            {
                (ResultRow? Proposal, IReadOnlyList<AiSourceEvidence> Evidence, IReadOnlyList<FlagRow> Flags)
                    aggregate = (null, [], []);
                try { aggregate = AiRunMapping.Proposal(handle, result, current!); }
                catch (InvalidOperationException)
                {
                    // No aggregate was attached until mapping completed.
                    result = new(AiOrchestrationOutcome.Failed, result.Eligibility,
                        Usage: result.Usage, Failure: AiFailureKind.ContractViolation);
                }
                // Attaching or saving errors must roll back the entire transaction,
                // not be mistaken for a harmless mapping failure.
                if (aggregate.Proposal is not null)
                {
                    db.AiExtractionResults.Add(aggregate.Proposal);
                    db.AiSourceEvidence.AddRange(aggregate.Evidence);
                    db.AiQualityReviewFlags.AddRange(aggregate.Flags);
                }
            }
            await UpdateUsageAsync(db, handle, result.Usage, token);
            run.State = "Finished";
            run.Outcome = result.Outcome.ToString();
            run.FailureKind = result.Failure?.ToString();
            run.FinishedUtc = TerminalTime(run);
            db.AuditLogs.Add(AiAudit.Create(AiAuditAction.RunFinished, handle.DocumentId, handle.Id,
                result.Outcome, result.Failure));
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return result;
        }
        catch (Exception) { throw new AiPersistenceException(handle.Id); }
    }

    public async Task CancelAsync(AiRunHandle handle, AiUsageDiagnostics? usage, CancellationToken token)
    {
        try
        {
            await using var db = await factory.CreateDbContextAsync(token);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            if (!await AiDatabaseLock.TryAcquireAsync(db, AiDatabaseLock.DocumentResource(handle.DocumentId), 5000, token))
                throw new AiPersistenceException(handle.Id);
            var run = await LoadRunningAsync(db, handle, token);
            await UpdateUsageAsync(db, handle, usage, token);
            run.State = "Cancelled";
            run.FinishedUtc = TerminalTime(run);
            db.AuditLogs.Add(AiAudit.Create(AiAuditAction.RunCancelled, handle.DocumentId, handle.Id));
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        }
        catch (Exception) { throw new AiPersistenceException(handle.Id); }
    }

    private static DateTime TerminalTime(AiExtractionRun run)
        => new(Math.Max(DateTime.UtcNow.Ticks, (run.StartedUtc ?? run.CreatedUtc).Ticks), DateTimeKind.Utc);

    private static async Task<AiExtractionRun> LoadRunningAsync(InsuranceAnalyzerDbContext db,
        AiRunHandle handle, CancellationToken token)
    {
        var run = await db.AiExtractionRuns.SingleOrDefaultAsync(x => x.Id == handle.Id, token);
        if (run is null || run.State != "Running" || run.PolicyDocumentId != handle.DocumentId ||
            run.Provider != handle.Provider || run.SourceFingerprint != handle.SourceFingerprint ||
            !run.RowVersion.SequenceEqual(handle.RowVersion))
            throw new AiPersistenceException(handle.Id);
        // EF also includes the tracked original rowversion in its UPDATE predicate.
        return run;
    }

    private static async Task UpdateUsageAsync(InsuranceAnalyzerDbContext db,
        AiRunHandle handle, AiUsageDiagnostics? usage, CancellationToken token)
    {
        if (handle.Provider != "OpenAI") return;
        var row = await db.AiUsageDiagnostics.SingleAsync(x => x.RunId == handle.Id, token);
        AiRunMapping.ApplyUsage(row, usage);
    }

    private static async Task<AiPolicyExtractionRequest?> ReadCurrentAsync(
        InsuranceAnalyzerDbContext db, int id, CancellationToken token)
    {
        var document = await PolicyDocumentService.ReadDocumentAsync(db, id, token);
        if (document is null) return null;
        var pages = await PolicyDocumentService.ReadPagesAsync(db, id, token);
        return AiInputPreparationService.Prepare(document, pages, token).Request;
    }
}
