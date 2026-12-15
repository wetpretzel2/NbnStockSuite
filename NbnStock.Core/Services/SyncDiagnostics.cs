using System.Diagnostics;

namespace NbnStock.Core.Services;

public enum SyncOperation
{
    AttachmentRetrieval,
    PdfProcessing,
    MissingPdf,
    Acknowledgement,
    TemporaryCleanup,
    MailboxDisposal,
    ImapClientDisposal
}

public enum SyncFailureCategory
{
    OperationFailed,
    InvalidData,
    LocalIo,
    Http
}

public sealed record SyncDiagnostic(
    SyncOperation Operation,
    Guid CorrelationId,
    int? MessageOrdinal = null,
    int? AttachmentOrdinal = null,
    SyncFailureCategory Category = SyncFailureCategory.OperationFailed,
    int? HttpStatus = null);

internal static class SyncDiagnostics
{
    internal static void ReportFailure(SyncDiagnostic context, Exception error, Action<SyncDiagnostic>? logger = null,
        string? applicationDataRoot = null)
    {
        var category = error switch
        {
            HttpRequestException => SyncFailureCategory.Http,
            InvalidDataException => SyncFailureCategory.InvalidData,
            IOException => SyncFailureCategory.LocalIo,
            _ => SyncFailureCategory.OperationFailed
        };
        var status = error is HttpRequestException { StatusCode: { } code } ? (int?)code : null;
        Report(context with { Category = category, HttpStatus = status is >= 100 and <= 599 ? status : null },
            logger, applicationDataRoot);
    }

    private static void Report(SyncDiagnostic diagnostic, Action<SyncDiagnostic>? logger, string? applicationDataRoot)
    {
        try
        {
            if (logger is null)
                LogSyncError(diagnostic, applicationDataRoot);
            else
                logger(diagnostic);
        }
        catch (Exception)
        {
            const string failure = "Email diagnostic logger failed. Check local log storage.";
            try { Trace.TraceError("{0}{1}{2}", diagnostic, Environment.NewLine, failure); }
            catch (Exception) { /* A failing trace listener must not interrupt sync. */ }
            try { Console.Error.WriteLine($"{diagnostic}{Environment.NewLine}{failure}"); }
            catch (Exception) { /* Standard error may also be unavailable. */ }
        }
    }

    private static void LogSyncError(SyncDiagnostic diagnostic, string? applicationDataRoot)
    {
        var folder = Path.Combine(applicationDataRoot ??
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NbnStockSuite", "JobCardErrors");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "sync-errors.txt"), $"[{DateTimeOffset.Now:O}] {diagnostic}{Environment.NewLine}");
    }
}
