using System.Data;
using InsuranceAnalyzer.Application.Ai;
using InsuranceAnalyzer.Infrastructure.Ai;
using Microsoft.EntityFrameworkCore;

namespace InsuranceAnalyzer.Infrastructure.Persistence;

internal sealed class AiInterruptedRunRecoveryService(
    IDbContextFactory<InsuranceAnalyzerDbContext> factory, AiExecutionGate gate)
    : IAiInterruptedRunRecoveryService
{
    public async Task<AiRecoveryOutcome> RecoverAsync(AiInterruptedRunRecoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!AiDurability.ValidRecoveryRequest(request)) return AiRecoveryOutcome.InvalidRequest;
        // Copy mutable rowversion before asynchronous work.
        var expected = new AiInterruptedRunRecoveryRequest
        {
            DocumentId = request.DocumentId, RunId = request.RunId,
            ConfirmedNoActiveWorker = true, ExpectedRowVersion = request.ExpectedRowVersion.ToArray()
        };
        if (!gate.TryEnter(expected.DocumentId)) return AiRecoveryOutcome.Busy;
        try
        {
            await using var db = await factory.CreateDbContextAsync(cancellationToken);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            if (!await AiDatabaseLock.TryAcquireAsync(db, AiDatabaseLock.DocumentResource(expected.DocumentId),
                0, cancellationToken)) return AiRecoveryOutcome.Busy;
            var run = await db.AiExtractionRuns.SingleOrDefaultAsync(r => r.Id == expected.RunId, cancellationToken);
            if (!AiDurability.CanRecover(run, expected, DateTime.UtcNow)) return AiRecoveryOutcome.NotRecoverable;
            run!.State = "Finished";
            run.Outcome = AiOrchestrationOutcome.Failed.ToString();
            run.FailureKind = AiFailureKind.Unexpected.ToString();
            run.FinishedUtc = DateTime.UtcNow;
            // Preserve existing usage/approval tombstone; no proposal or provider call.
            db.AuditLogs.Add(AiAudit.Create(AiAuditAction.InterruptedRunRecovered,
                run.PolicyDocumentId, run.Id, AiOrchestrationOutcome.Failed, AiFailureKind.Unexpected));
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return AiRecoveryOutcome.Recovered;
        }
        catch (Exception) { throw new AiPersistenceException(expected.RunId); }
        finally { gate.Exit(expected.DocumentId); }
    }
}
