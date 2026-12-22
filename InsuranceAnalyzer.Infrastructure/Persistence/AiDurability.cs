using System.Globalization;
using System.Text.Json;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Core.Entities;
using InsuranceAnalyzer.Core.Entities.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InsuranceAnalyzer.Infrastructure.Persistence;

// Transaction-owned SQL Server application locks; no lock/connection held over
// the network call. A durable Running row prevents admission and deletion
// between transactions. Every participating mutation acquires document first.
internal static class AiDatabaseLock
{
    internal static string DocumentResource(int id) => "InsuranceAnalyzer:AI:document:" +
        id.ToString(CultureInfo.InvariantCulture);
    internal static string ApprovalResource(string digest) => "InsuranceAnalyzer:AI:approval:" + digest;

    internal static async Task<bool> TryAcquireAsync(InsuranceAnalyzerDbContext db, string resource,
        int timeoutMilliseconds, CancellationToken token)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("AI database lock requires a transaction.");
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive',
                @LockOwner = 'Transaction', @LockTimeout = @timeout, @DbPrincipal = 'public';
            SELECT @result;
            """;
        var name = command.CreateParameter();
        name.ParameterName = "@resource";
        name.Value = resource;
        command.Parameters.Add(name);
        var timeout = command.CreateParameter();
        timeout.ParameterName = "@timeout";
        timeout.Value = timeoutMilliseconds;
        command.Parameters.Add(timeout);
        var result = await command.ExecuteScalarAsync(token);
        if (result is int code && code >= 0) return true;
        if (result is int timedOut && timedOut == -1) return false;
        token.ThrowIfCancellationRequested();
        throw new InvalidOperationException("AI database lock could not be acquired.");
    }
}

internal sealed class AiAdmissionRejectedException(AiPersistedRefusalReason reason)
    : InvalidOperationException("AI extraction admission was refused.")
{
    internal AiPersistedRefusalReason Reason { get; } = reason;
}

internal static class AiDurability
{
    internal static string ApprovalHash(Guid id)
        => id == Guid.Empty ? throw new ArgumentException("Approval identity is missing.")
            : OpenAiPayloadPreparation.Hash(id.ToString("N"));

    // All prior attempts (including failed/cancelled) block implicit retry:
    // an uncertain provider charge can already have occurred. Config/pricing/
    // credential changes alone do not authorize a new identical attempt.
    internal static AiPersistedRefusalReason? Admission(bool active, bool consumed, bool duplicate,
        bool explicitlyAuthorizedReextraction)
        => active ? AiPersistedRefusalReason.DocumentBusy :
           consumed ? AiPersistedRefusalReason.ApprovalAlreadyConsumed :
           duplicate && !explicitlyAuthorizedReextraction ? AiPersistedRefusalReason.DuplicateAttempt : null;

    internal static AiAuthorizationConsumption Consume(long runId, AiPersistedAuthorization approval, DateTime now)
        => new()
        {
            ApprovalHash = ApprovalHash(approval.ApprovalId), RunId = runId,
            ConsumedUtc = now, ReextractionAuthorized = approval.AllowReextraction
        };

    internal static bool ValidRecoveryRequest(AiInterruptedRunRecoveryRequest? request)
        => request is { DocumentId: > 0, RunId: > 0, ConfirmedNoActiveWorker: true,
            ExpectedRowVersion: { Length: 8 } };

    // Age is an additional conservative guard, NOT evidence a worker is dead.
    // No time-based auto recovery; operator must explicitly attest quiescence.
    internal static bool CanRecover(AiExtractionRun? run, AiInterruptedRunRecoveryRequest request, DateTime now)
        => ValidRecoveryRequest(request) && run is not null && run.Id == request.RunId &&
           run.PolicyDocumentId == request.DocumentId && run.State == "Running" &&
           run.StartedUtc is DateTime started && now - started >= TimeSpan.FromHours(2) &&
           run.RowVersion.SequenceEqual(request.ExpectedRowVersion);
}

internal enum AiAuditAction
{
    RunStarted, ReextractionStarted, ApprovalConsumed, AdmissionBusy, AdmissionDuplicate,
    AdmissionReplay, AdmissionSourceChanged, RunFinished, RunCancelled, InterruptedRunRecovered,
    DocumentAiHistoryDeleted
}

internal static class AiAudit
{
    // Strictly allowlisted metadata. Audit survives document deletion; never
    // put policy text, filenames, fingerprint/hash, approval ID, actor name,
    // provider response, exception text or costs in this event.
    internal static AuditLog Create(AiAuditAction action, int documentId, long? runId = null,
        AiOrchestrationOutcome? outcome = null, AiFailureKind? failure = null)
    {
        if (!Enum.IsDefined(action) || documentId <= 0 || runId is <= 0 ||
            outcome.HasValue && !Enum.IsDefined(outcome.Value) ||
            failure.HasValue && !Enum.IsDefined(failure.Value))
            throw new InvalidOperationException("Invalid AI audit event.");
        return new AuditLog
        {
            EntityName = runId.HasValue ? "AiExtractionRun" : "AiExtractionDocument",
            EntityId = (runId ?? documentId).ToString(CultureInfo.InvariantCulture),
            Action = action.ToString(), CreatedUtc = DateTime.UtcNow,
            DetailsJson = JsonSerializer.Serialize(new
            {
                DocumentId = documentId, RunId = runId,
                Outcome = outcome?.ToString(), FailureKind = failure?.ToString()
            })
        };
    }
}
