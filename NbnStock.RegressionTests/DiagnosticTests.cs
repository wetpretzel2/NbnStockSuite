using System.Diagnostics;
using System.Net;
using NbnStock.Core.Services;

internal static class DiagnosticTests
{
    private const string ProviderId = "sentinel-provider-id";
    private const string LoggerSecret = "sentinel-logger-secret";
    private static readonly Guid FirstSyncId = new("07ccfbea-aca6-4f88-a11c-795aaef53e2b");
    private static readonly Guid SecondSyncId = new("aa5f23b3-d261-4b55-8d66-d05048bf82dc");
    private static readonly string[] Secrets =
    [
        ProviderId, LoggerSecret, "sentinel-outer", "sentinel-inner", "sentinel-access",
        "sentinel-refresh", "sentinel-code", "sentinel-verifier", "sentinel-client-secret",
        "sentinel-request", "sentinel-response", "sentinel-data"
    ];

    private static Exception ProviderFailure()
    {
        var http = new HttpRequestException(
            "sentinel-inner: Authorization: Bearer sentinel-access; response=sentinel-response",
            null, HttpStatusCode.BadGateway);
        http.Data["request"] = "sentinel-request: refresh_token=sentinel-refresh&client_secret=sentinel-client-secret";
        http.Data["callback"] = "http://127.0.0.1:12345/?code=sentinel-code&verifier=sentinel-verifier";
        http.Data["sentinel-data"] = "sentinel-data";
        var aggregate = new AggregateException("sentinel-outer", http, new IOException("sentinel-refresh"));
        aggregate.Data["request Authorization"] = "Bearer sentinel-access";
        return aggregate;
    }

    public static async Task RunAsync()
    {
        var injected = new List<SyncDiagnostic>();
        await RunSyncAsync(injected.Add);
        var diagnostic = injected.Single();
        CheckOutput(diagnostic.ToString(), diagnostic, "injected logger");
        if (diagnostic.CorrelationId == Guid.Empty || diagnostic.MessageOrdinal != 1 ||
            diagnostic.AttachmentOrdinal != 1 || diagnostic.Category != SyncFailureCategory.OperationFailed)
            throw new Exception("Injected logger lost safe correlation, ordinals or category.");
        Console.WriteLine("PASS Diagnostic logger receives only safe context during continued sync");

        var directory = Directory.CreateTempSubdirectory("nbn-diagnostics-");
        try
        {
            await RunSyncAsync(null, directory.FullName);
            var file = File.ReadAllText(LogPath(directory.FullName));
            CheckOutput(file, null, "diagnostic file");
            if (!file.Contains(FirstSyncId.ToString(), StringComparison.Ordinal))
                throw new Exception("The default file logger lost the sync correlation.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
        Console.WriteLine("PASS Diagnostic file retains context without provider details");

        foreach (var (sink, output) in await CaptureFallbacksAsync(logger => RunSyncAsync(logger)))
        {
            CheckOutput(output, null, sink);
        }
        Console.WriteLine("PASS Trace and stderr report failed loggers without exception details");

        SyncDiagnostic? httpDiagnostic = null;
        SyncDiagnostics.ReportFailure(new(SyncOperation.AttachmentRetrieval, Guid.NewGuid()),
            new HttpRequestException("sentinel-response", ProviderFailure(), HttpStatusCode.BadGateway),
            entry => httpDiagnostic = entry);
        if (httpDiagnostic is not { Category: SyncFailureCategory.Http, HttpStatus: 502 })
            throw new Exception("HTTP diagnostic lost its numeric status or category.");
        RequireNoSecrets(httpDiagnostic.ToString(), "HTTP diagnostic");

        var guidance = new[]
        {
            (EmailErrorOperation.MicrosoftSignIn, "Email Settings"),
            (EmailErrorOperation.MicrosoftTokenAcquisition, "sign in again"),
            (EmailErrorOperation.Sync, "then retry")
        };
        foreach (var (operation, action) in guidance)
        {
            var message = EmailErrorPresentation.MessageFor(operation);
            RequireNoSecrets(message, "email dialog");
            if (!message.Contains(action, StringComparison.Ordinal))
                throw new Exception("Email dialog lost actionable guidance.");
        }
        Console.WriteLine("PASS HTTP diagnostic and shared email dialog presentation expose only safe details");

        await CheckMailboxFailureDiagnosticsAsync();
        await CheckConcurrentCorrelationAsync();
        CheckHttpStatuses();
    }

    private static string LogPath(string root) => Path.Combine(root, "NbnStockSuite", "JobCardErrors", "sync-errors.txt");

    private static async Task<(string Sink, string Output)[]> CaptureFallbacksAsync(Func<Action<SyncDiagnostic>, Task> run)
    {
        using var traceOutput = new StringWriter();
        using var stderr = new StringWriter();
        using var trace = new TextWriterTraceListener(traceOutput);
        var originalError = Console.Error;
        Trace.Listeners.Add(trace);
        Console.SetError(stderr);
        try
        {
            await run(_ => throw new IOException(LoggerSecret, ProviderFailure()));
            trace.Flush();
        }
        finally
        {
            Console.SetError(originalError);
            Trace.Listeners.Remove(trace);
        }
        (string Sink, string Output)[] outputs = [("Trace", traceOutput.ToString()), ("stderr", stderr.ToString())];
        if (outputs.Any(entry => !entry.Output.Contains("Email diagnostic logger failed", StringComparison.Ordinal)))
            throw new Exception("Fallback did not include the safe logger failure message.");
        return outputs;
    }

    private static async Task CheckMailboxFailureDiagnosticsAsync()
    {
        var injected = new List<SyncDiagnostic>();
        await RunMailboxFailuresAsync(injected.Add);
        CheckMailboxFailure(injected.Select(entry => entry.ToString()).ToArray(), "injected logger",
            SyncOperation.AttachmentRetrieval, SyncFailureCategory.InvalidData, 1);
        CheckMailboxFailure(injected.Select(entry => entry.ToString()).ToArray(), "injected logger",
            SyncOperation.Acknowledgement, SyncFailureCategory.LocalIo, 2);
        if (injected.Count != 2 || injected.Any(entry => entry.AttachmentOrdinal is not null))
            throw new Exception("Unexpected diagnostic records for failed mailbox operations.");

        var directory = Directory.CreateTempSubdirectory("nbn-mailbox-diagnostics-");
        try
        {
            await RunMailboxFailuresAsync(null, directory.FullName);
            var lines = File.ReadAllLines(LogPath(directory.FullName));
            CheckMailboxFailure(lines, "default diagnostic file", SyncOperation.AttachmentRetrieval, SyncFailureCategory.InvalidData, 1);
            CheckMailboxFailure(lines, "default diagnostic file", SyncOperation.Acknowledgement, SyncFailureCategory.LocalIo, 2);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        foreach (var (sink, output) in await CaptureFallbacksAsync(logger => RunMailboxFailuresAsync(logger)))
        {
            var lines = output.Split(Environment.NewLine);
            CheckMailboxFailure(lines, sink, SyncOperation.AttachmentRetrieval, SyncFailureCategory.InvalidData, 1);
            CheckMailboxFailure(lines, sink, SyncOperation.Acknowledgement, SyncFailureCategory.LocalIo, 2);
        }
        Console.WriteLine("PASS Retrieval and acknowledgement failures retain safe diagnostics at all sync sinks");
    }

    private static void CheckMailboxFailure(string[] lines, string sink, SyncOperation operation,
        SyncFailureCategory category, int ordinal)
    {
        foreach (var output in lines)
            RequireNoSecrets(output, sink);
        var line = lines.Single(entry => entry.Contains($"Operation = {operation},", StringComparison.Ordinal));
        if (!line.Contains($"Category = {category},", StringComparison.Ordinal) ||
            !line.Contains($"MessageOrdinal = {ordinal},", StringComparison.Ordinal) ||
            !line.Contains($"CorrelationId = {FirstSyncId},", StringComparison.Ordinal))
            throw new Exception($"Wrong category, local ordinal or sync correlation for {operation} in {sink}.");
    }

    private static async Task RunMailboxFailuresAsync(Action<SyncDiagnostic>? logger, string? applicationDataRoot = null)
    {
        var fetches = 0;
        var acknowledgements = 0;
        var processed = 0;
        var mailbox = new FakeMailbox
        {
            OnFetch = _ =>
            {
                if (++fetches == 1)
                    throw new InvalidDataException("sentinel-outer", ProviderFailure());
            },
            OnAcknowledge = _ =>
            {
                if (++acknowledgements == 1)
                    throw new IOException("sentinel-outer", ProviderFailure());
            }
        };
        mailbox.Messages[ProviderId + "-fetch"] = [new("synthetic.pdf", [])];
        mailbox.Messages[ProviderId + "-ack"] = [new("synthetic.pdf", [])];
        mailbox.Messages["independent"] = [new("independent.pdf", [])];
        var service = new EmailHookService((_, _) => mailbox, () => FirstSyncId, logger, applicationDataRoot);
        var result = await service.ProcessUnreadJobCardsAsync(_ =>
        {
            processed++;
            return Task.CompletedTask;
        });
        if (result != (1, 2) || fetches != 3 || processed != 2 || mailbox.Attempts != 2 ||
            mailbox.DisposalCount != 1 || !mailbox.Acknowledged.SequenceEqual(["independent"]))
            throw new Exception("Failed retrieval or acknowledgement changed later processing or read flags.");
    }

    private static async Task CheckConcurrentCorrelationAsync()
    {
        var diagnostics = new List<SyncDiagnostic>();
        var issuedIds = new Queue<Guid>([FirstSyncId, SecondSyncId]);
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDisconnect = new IOException("first disconnect");
        var secondDisconnect = new IOException("second disconnect");
        var service = new EmailHookService((_, id) =>
        {
            var adapter = new MailKitJobCardMailbox(new EmailConfig(), null, id);
            var mailbox = new FakeMailbox
            {
                OnDispose = async () =>
                {
                    await using var client = adapter;
                    await client.DisposeClientAsync(
                        () => Task.FromException(id == FirstSyncId ? firstDisconnect : secondDisconnect),
                        () => throw new IOException("sentinel-outer"), diagnostics.Add);
                }
            };
            mailbox.Messages[ProviderId] = [new("synthetic.pdf", [])];
            return mailbox;
        }, issuedIds.Dequeue, diagnostics.Add);

        async Task ExpectDisconnectAsync(Task sync, Exception expected)
        {
            try
            {
                await sync;
                throw new Exception("The primary disconnect failure was swallowed.");
            }
            catch (IOException error) when (ReferenceEquals(error, expected)) { }
        }

        var first = service.ProcessUnreadJobCardsAsync(async _ =>
        {
            firstEntered.SetResult();
            await finishFirst.Task;
            throw ProviderFailure();
        });
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await ExpectDisconnectAsync(service.ProcessUnreadJobCardsAsync(_ => throw ProviderFailure()), secondDisconnect);
        }
        finally
        {
            finishFirst.SetResult();
            await ExpectDisconnectAsync(first, firstDisconnect);
        }

        (Guid, SyncOperation)[] expected =
        [
            (SecondSyncId, SyncOperation.PdfProcessing), (SecondSyncId, SyncOperation.ImapClientDisposal),
            (FirstSyncId, SyncOperation.PdfProcessing), (FirstSyncId, SyncOperation.ImapClientDisposal)
        ];
        if (issuedIds.Count != 0 || !diagnostics.Select(entry => (entry.CorrelationId, entry.Operation)).SequenceEqual(expected))
            throw new Exception("Coordinator or IMAP disposal used the wrong sync correlation.");
        foreach (var entry in diagnostics)
            RequireNoSecrets(entry.ToString(), "overlapping sync diagnostics");
        Console.WriteLine("PASS Overlapping syncs keep their local correlation through IMAP disposal");
    }

    private static void CheckHttpStatuses()
    {
        (int? Input, int? Expected)[] statuses = [(502, 502), (null, null), (100, 100), (599, 599),
            (99, null), (600, null), (-1, null), (123456789, null)];
        foreach (var (input, expected) in statuses)
        {
            var failure = new HttpRequestException("sentinel-response", ProviderFailure(), (HttpStatusCode?)input);
            CheckHttpStatus(failure, SyncFailureCategory.Http, expected);
        }
        CheckHttpStatus(ProviderFailure(), SyncFailureCategory.OperationFailed, null);
        CheckHttpStatus(new IOException("sentinel-outer", new HttpRequestException("sentinel-inner", null,
            HttpStatusCode.BadGateway)), SyncFailureCategory.LocalIo, null);
        Console.WriteLine("PASS HTTP status accepts 100 through 599 and ignores nested, absent or invalid values");
    }

    private static void CheckHttpStatus(Exception failure, SyncFailureCategory category, int? expected)
    {
        SyncDiagnostic? diagnostic = null;
        SyncDiagnostics.ReportFailure(new(SyncOperation.AttachmentRetrieval, FirstSyncId), failure, entry => diagnostic = entry);
        if (diagnostic is null || diagnostic.Category != category || diagnostic.HttpStatus != expected)
            throw new Exception("Unexpected diagnostic HTTP status or category.");
        RequireNoSecrets(diagnostic.ToString(), "HTTP status diagnostic");
    }

    private static async Task RunSyncAsync(Action<SyncDiagnostic>? logger, string? applicationDataRoot = null)
    {
        var mailbox = new FakeMailbox();
        mailbox.Messages[ProviderId] = [new("synthetic.pdf", [])];
        mailbox.Messages["independent"] = [new("independent.pdf", [])];
        var processed = 0;
        var service = new EmailHookService((_, _) => mailbox, () => FirstSyncId, logger, applicationDataRoot);
        var result = await service.ProcessUnreadJobCardsAsync(_ =>
        {
            if (++processed == 1)
                throw ProviderFailure();
            return Task.CompletedTask;
        });
        if (result != (1, 1) || mailbox.Attempts != 1 || mailbox.DisposalCount != 1 ||
            !mailbox.Acknowledged.SequenceEqual(["independent"]))
            throw new Exception("Diagnostics changed processing, acknowledgement or disposal.");
    }

    private static void CheckOutput(string output, SyncDiagnostic? diagnostic, string sink)
    {
        RequireNoSecrets(output, sink);
        if (!output.Contains("PdfProcessing", StringComparison.Ordinal) ||
            !output.Contains("MessageOrdinal = 1", StringComparison.Ordinal) ||
            !output.Contains("AttachmentOrdinal = 1", StringComparison.Ordinal) ||
            (diagnostic is not null && !output.Contains(diagnostic.CorrelationId.ToString(), StringComparison.Ordinal)))
            throw new Exception($"Safe context missing from {sink}.");
    }

    private static void RequireNoSecrets(string output, string sink)
    {
        if (Secrets.Any(secret => output.Contains(secret, StringComparison.Ordinal)))
            throw new Exception($"Sensitive sentinel reached {sink}.");
    }
}
