using InsuranceAnalyzer.Application.Documents;
using InsuranceAnalyzer.Core.Entities;
using InsuranceAnalyzer.Infrastructure.Documents.Extraction;
using InsuranceAnalyzer.Infrastructure.Ai;
using InsuranceAnalyzer.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Cryptography;

namespace InsuranceAnalyzer.Infrastructure.Documents;

public sealed class PolicyDocumentService(
    IDbContextFactory<InsuranceAnalyzerDbContext> contextFactory,
    IDocumentStorageService storage,
    HybridPdfTextExtractionService pdfTextExtractor,
    IOptions<DocumentStorageOptions> options,
    ILogger<PolicyDocumentService> logger,
    AiExecutionGate aiGate)
    : IPolicyDocumentService, IPolicyDocumentSnapshotReader
{
    public async Task<IReadOnlyList<PolicyDocumentDto>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        await using var db =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);

        return await db.PolicyDocuments
            .AsNoTracking()
            .OrderByDescending(x => x.UploadedUtc)
            .Select(x => new PolicyDocumentDto(
                x.Id,
                x.InsurancePolicyId,
                x.InsurancePolicy!.PolicyNumber,
                x.InsurancePolicy.PolicyholderName,
                x.OriginalFileName,
                x.FileSizeBytes,
                x.ProcessingStatus,
                x.UploadedUtc,
                x.PageCount,
                x.ExtractedText,
                x.ProcessingError))
            .ToListAsync(cancellationToken);
    }

    public async Task<PolicyDocumentDto?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        await using var db =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);

        return await ReadDocumentAsync(db, id, cancellationToken);
    }

    internal static async Task<PolicyDocumentDto?> ReadDocumentAsync(
        InsuranceAnalyzerDbContext db, int id, CancellationToken cancellationToken)
    {
        return await db.PolicyDocuments
            .AsNoTracking()
            .Where(x => x.Id == id)
            .Select(x => new PolicyDocumentDto(
                x.Id,
                x.InsurancePolicyId,
                x.InsurancePolicy!.PolicyNumber,
                x.InsurancePolicy.PolicyholderName,
                x.OriginalFileName,
                x.FileSizeBytes,
                x.ProcessingStatus,
                x.UploadedUtc,
                x.PageCount,
                x.ExtractedText,
                x.ProcessingError))
            .SingleOrDefaultAsync(cancellationToken);
    }



    public async Task<PolicyDocument> UploadAsync(
        int insurancePolicyId,
        string originalFileName,
        string contentType,
        long fileSizeBytes,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "Upload started. PolicyId={PolicyId}, File={File}, Size={Size}, ContentType={ContentType}",
            insurancePolicyId,
            originalFileName,
            fileSizeBytes,
            contentType);

        if (fileSizeBytes <= 0)
            throw new InvalidOperationException(
                "The selected file is empty.");

        if (fileSizeBytes > options.Value.MaxFileSizeBytes)
            throw new InvalidOperationException(
                $"Maximum PDF size is " +
                $"{options.Value.MaxFileSizeBytes / 1024 / 1024} MB.");

        await using var buffer = new MemoryStream();

        await content.CopyToAsync(buffer, cancellationToken);

        var bytes = buffer.ToArray();

        // Verify the PDF signature.
        if (bytes.Length < 5 ||
            bytes[0] != '%' ||
            bytes[1] != 'P' ||
            bytes[2] != 'D' ||
            bytes[3] != 'F' ||
            bytes[4] != '-')
        {
            throw new InvalidOperationException(
                "The selected file is not a valid PDF.");
        }

        var hash = Convert.ToHexString(
            SHA256.HashData(bytes));

        await using var db =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);

        var policyExists =
            await db.InsurancePolicies.AnyAsync(
                x => x.Id == insurancePolicyId,
                cancellationToken);

        if (!policyExists)
            throw new InvalidOperationException(
                "The selected insurance policy does not exist.");

        var duplicateExists =
            await db.PolicyDocuments.AnyAsync(
                x => x.InsurancePolicyId == insurancePolicyId &&
                     x.Sha256 == hash,
                cancellationToken);

        if (duplicateExists)
            throw new InvalidOperationException(
                "This PDF has already been uploaded for this policy.");

        var safeOriginalName =
            Path.GetFileName(originalFileName);

        var storedFileName =
            $"{Guid.NewGuid():N}.pdf";

        await using var saveStream = new MemoryStream(bytes);

        var storagePath =
            await storage.SaveAsync(
                insurancePolicyId,
                storedFileName,
                saveStream,
                cancellationToken);

        var document = new PolicyDocument
        {
            InsurancePolicyId = insurancePolicyId,
            OriginalFileName = safeOriginalName,
            StoredFileName = storedFileName,
            StoragePath = storagePath,
            ContentType = "application/pdf",
            FileSizeBytes = bytes.LongLength,
            Sha256 = hash,
            ProcessingStatus = "Processing",
            UploadedUtc = DateTime.UtcNow
        };

        db.PolicyDocuments.Add(document);

        // Save the parent document first to obtain its ID.
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            var physicalPath =
                storage.GetPhysicalPath(storagePath);

            var extraction =
                await pdfTextExtractor.ExtractAsync(
                    physicalPath,
                    cancellationToken);

            // Preserve the existing combined-text format.
            document.ExtractedText = extraction.FullText;
            document.PageCount = extraction.PageCount;

            // Phase 2D.2C:
            // The validator already ran in the extraction service.
            // Map the validated page results to database entities.
            var pageEntities = extraction.Pages
                .Select(page =>
                    PolicyDocumentPageMapper.ToEntity(
                        document.Id,
                        page))
                .ToList();

            // Check completeness before inserting records.
            if (pageEntities.Count != extraction.PageCount)
            {
                throw new InvalidOperationException(
                    "Extracted page count does not match " +
                    "the number of page diagnostics.");
            }

            // The database has a unique index on
            // (PolicyDocumentId, PageNumber).
            db.PolicyDocumentPages.AddRange(pageEntities);

            // Preserve the existing processing status rules.
            if (!extraction.HasText)
            {
                document.ProcessingStatus = "Failed";
            }
            else if (extraction.EmptyPageCount > 0)
            {
                document.ProcessingStatus = "PartiallyCompleted";
            }
            else if (extraction.UsedOcr)
            {
                document.ProcessingStatus = "CompletedHybrid";
            }
            else
            {
                document.ProcessingStatus = "Completed";
            }

            document.ProcessingError = null;

            // EF Core saves the updated document and the new
            // page records together in a transaction.
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Document {DocumentId} processed. " +
                "Pages={PageCount}, " +
                "PageRecords={RecordCount}, " +
                "Status={Status}",
                document.Id,
                extraction.PageCount,
                pageEntities.Count,
                document.ProcessingStatus);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // Do not hide request cancellation as extraction success.
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Document processing or diagnostic persistence " +
                "failed for DocumentId={DocumentId}.",
                document.Id);

            // If page inserts were pending when SaveChanges failed,
            // remove them from the EF Core change tracker before
            // saving the failed document status.
            foreach (var entry in db.ChangeTracker
                         .Entries<PolicyDocumentPage>()
                         .Where(x => x.State == EntityState.Added)
                         .ToList())
            {
                entry.State = EntityState.Detached;
            }

            document.Pages.Clear();

            document.ProcessingStatus = "Failed";

            var errorMessage =
                ex.GetBaseException().Message;

            document.ProcessingError =
                errorMessage.Length > 2000
                    ? errorMessage[..2000]
                    : errorMessage;

            await db.SaveChangesAsync(cancellationToken);
        }

        return document;
    }


    public async Task<PolicyDocumentFile?> GetFileAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        await using var db =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);

        var document =
            await db.PolicyDocuments
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.Id == id,
                    cancellationToken);

        if (document is null)
            return null;

        var stream =
            await storage.OpenReadAsync(
                document.StoragePath,
                cancellationToken);

        if (stream is null)
            return null;

        return new PolicyDocumentFile(
            stream,
            document.ContentType,
            document.OriginalFileName);
    }

    public async Task DeleteAsync(
        int id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Same singleton as both orchestration paths: never remove the PDF
        // while an extraction or its terminal transaction is in progress.
        if (!aiGate.TryEnter(id))
            throw new InvalidOperationException("Document is busy with AI extraction or deletion. Retry later.");
        try
        {
            await using var db =
                await contextFactory.CreateDbContextAsync(
                    cancellationToken);

            // Serialize deletion with admission/terminal writes across cooperating
            // processes. The durable Running row remains locked out until recovery.
            await using var tx = await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, cancellationToken);
            if (!await AiDatabaseLock.TryAcquireAsync(db, AiDatabaseLock.DocumentResource(id), 0, cancellationToken) ||
                await db.AiExtractionRuns.AnyAsync(r => r.PolicyDocumentId == id && r.State == "Running", cancellationToken))
                throw new InvalidOperationException("Document is busy with AI extraction or deletion. Retry later.");

            var document =
                await db.PolicyDocuments
                    .SingleOrDefaultAsync(
                        x => x.Id == id,
                        cancellationToken);

            if (document is null)
                return;

            if (await db.AiExtractionRuns.AnyAsync(r => r.PolicyDocumentId == id, cancellationToken))
                db.AuditLogs.Add(AiAudit.Create(AiAuditAction.DocumentAiHistoryDeleted, id));

            db.PolicyDocuments.Remove(document);
            // Execute SQL writes first, without committing. Constraint or audit
            // failures must not remove the only physical copy of a document.
            await db.SaveChangesAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            // A storage failure before removal rolls back the SQL transaction.
            // After removal, finish the commit independently of caller cancellation.
            // SQL and filesystem remain non-atomic; a crash or uncertain commit
            // still requires manual reconciliation against a backup.
            await storage.DeleteAsync(document.StoragePath, CancellationToken.None);
            using var commitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await tx.CommitAsync(commitTimeout.Token);
            }
            catch (Exception)
            {
                // Do not claim either commit or rollback if SQL did not confirm it.
                // No sensitive path, policy text, or connection detail in this message.
                logger.LogError("Deletion commit could not be confirmed for DocumentId={DocumentId}. Manual reconciliation required.", id);
                throw new InvalidOperationException("Document deletion could not be confirmed. Check the database and file backup before retrying.");
            }
        }
        finally { aiGate.Exit(id); }
    }
    public async Task<IReadOnlyList<PolicyDocumentPageDto>> GetPagesAsync(
    int documentId,
    CancellationToken cancellationToken = default)
    {
        if (documentId <= 0)
            throw new ArgumentOutOfRangeException(nameof(documentId));

        await using var db =
            await contextFactory.CreateDbContextAsync(
                cancellationToken);

        return await ReadPagesAsync(db, documentId, cancellationToken);
    }

    internal static async Task<IReadOnlyList<PolicyDocumentPageDto>> ReadPagesAsync(
        InsuranceAnalyzerDbContext db, int documentId, CancellationToken cancellationToken)
    {
        var pages = await db.PolicyDocumentPages
            .AsNoTracking()
            .Where(x => x.PolicyDocumentId == documentId)
            .OrderBy(x => x.PageNumber)
            .ToListAsync(cancellationToken);

        return pages
            .Select(PolicyDocumentPageMapper.ToDto)
            .ToList();
    }

    public async Task<(PolicyDocumentDto? Document, IReadOnlyList<PolicyDocumentPageDto> Pages)> ReadAiSnapshotAsync(
        int documentId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(documentId);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        var document = await ReadDocumentAsync(db, documentId, cancellationToken);
        IReadOnlyList<PolicyDocumentPageDto> pages = document?.ProcessingStatus is
            "Completed" or "CompletedHybrid" or "PartiallyCompleted"
            ? await ReadPagesAsync(db, documentId, cancellationToken) : [];
        await transaction.CommitAsync(cancellationToken);
        return (document, pages);
    }
}