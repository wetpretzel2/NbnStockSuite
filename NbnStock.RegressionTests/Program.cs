using System.Text;
using NbnStock.Core.Models;
using Microsoft.Data.Sqlite;
using NbnStock.Core.Data;
using NbnStock.Core.Services;

if (args.Length > 0)
{
    await SecurityTests.RunChildAsync(args);
    return;
}

await Run("Same hardware job twice", database =>
{
    SeedOdu(database);
    var card = Install("001-EX", "S12345");
    Process(database, card);
    Process(database, card);
    ExpectState(database, jobs: 1, plates: 4, brackets: 4);
    ExpectScalar(database, "SELECT Status FROM SerialisedUnits WHERE SerialNumber = '12345'", "Installed");
    ExpectScalar(database, "SELECT WorkOrderId FROM ProcessedJobs", "001-EX");
});

await Run("Consumables-only job replay", database =>
{
    Process(database, Install("101"));
    Process(database, Install("101"), "renamed.pdf");
    ExpectState(database, jobs: 1, plates: 4, brackets: 5);
});

await Run("Transaction failure rolls back stock and ledger, then retries", database =>
{
    SeedOdu(database);
    Execute(database, "UPDATE StockItems SET Quantity = 0 WHERE Name = 'ODU Mounting Bracket'");
    ExpectFailure(() => Process(database, Install("102", "S12345")), "Insufficient stock");
    ExpectState(database, jobs: 0, plates: 5, brackets: 0);
    ExpectScalar(database, "SELECT Status FROM SerialisedUnits WHERE SerialNumber = '12345'", "OnHand");

    Execute(database, "UPDATE StockItems SET Quantity = 5 WHERE Name = 'ODU Mounting Bracket'");
    Process(database, Install("102", "S12345"));
    ExpectState(database, jobs: 1, plates: 4, brackets: 4);
});

await RunAsync("Committed card replays after failed mailbox acknowledgement", async database =>
{
    var first = new FakeMailbox { FailAcknowledgement = true };
    first.Messages["uid-1"] = [Card("103", "original.pdf")];
    await Sync(database, first, 0, 1);
    if (first.Attempts != 1)
        throw new Exception("Acknowledgement was not attempted.");
    ExpectState(database, jobs: 1, plates: 4, brackets: 5);

    var retry = new FakeMailbox();
    retry.Messages["uid-1"] = [Card("103", "renamed.pdf")];
    await Sync(database, retry, 1, 0, "uid-1");
    ExpectState(database, jobs: 1, plates: 4, brackets: 5);
});

await Run("Different legitimate jobs with identical materials", database =>
{
    Process(database, Install("104"));
    Process(database, Install("105"));
    ExpectState(database, jobs: 2, plates: 3, brackets: 5);
});

await Run("NSI assessment followed by the completed installation", database =>
{
    Assess(database, "106");
    ExpectState(database, jobs: 0, plates: 5, brackets: 5);

    Process(database, Install("106"));
    ExpectState(database, jobs: 1, plates: 4, brackets: 5);
});

await Run("Repeated NSI assessments remain no-ops", database =>
{
    Assess(database, "107");
    Assess(database, "107");
    ExpectState(database, jobs: 0, plates: 5, brackets: 5);
});

await Run("Completed NSI installation allocates stock once", database =>
{
    SeedOdu(database);
    Assess(database, "108");
    Process(database, Install("108", "S12345"));
    Process(database, Install("108", "S12345"));
    ExpectState(database, jobs: 1, plates: 4, brackets: 4);
    ExpectScalar(database, "SELECT Status FROM SerialisedUnits WHERE SerialNumber = '12345'", "Installed");
});

await Run("Revised card with different stock effects requires reconciliation", database =>
{
    Process(database, Install("109"));
    ExpectFailure(() => Process(database, Install("109") + "\nCable Type Used: CAT6"),
        "already processed with different stock effects");
    ExpectState(database, jobs: 1, plates: 4, brackets: 5);
});

await Run("Malformed, missing, and conflicting IDs leave inventory and ledger untouched", database =>
{
    SeedOdu(database);
    var rejectedCards = new[]
    {
        Install("A,100", "S12345"),
        "Work Order ID\n:110\nJob Type: WNTD Install",
        "Work Order ID:\nJob Type: WNTD Install",
        Install("110", "S12345") + "\nWork Order ID: 111",
        Install("110", "S12345") + " Work Order ID: 111"
    };
    foreach (var card in rejectedCards)
    {
        ExpectFailure(() => Process(database, card), "Work Order ID");
        ExpectState(database, jobs: 0, plates: 5, brackets: 5);
        ExpectScalar(database, "SELECT Status FROM SerialisedUnits WHERE SerialNumber = '12345'", "OnHand");
    }
});

await Run("Same-line and next-line IDs preserve their exact characters", database =>
{
    Process(database, "Fixed Wireless Job Details Work Order ID: 00a.Address/100 Job Type: WNTD Install");
    Process(database, Install("000110"));
    ExpectState(database, jobs: 2, plates: 3, brackets: 5);
    ExpectScalar(database, "SELECT COUNT(*) FROM ProcessedJobs WHERE WorkOrderId = '00a.Address/100'", 1L);
    ExpectScalar(database, "SELECT COUNT(*) FROM ProcessedJobs WHERE WorkOrderId = '000110'", 1L);
});

await Run("Additive migration preserves legacy stock and is repeatable", database =>
{
    Execute(database, """
        DROP TABLE ProcessedJobs;
        UPDATE StockItems SET Quantity = 17 WHERE Name = 'Cat 5e Wallplate';
        """);
    SeedOdu(database);
    DatabaseInitialiser.InitialiseDatabase(database);
    Process(database, Install("112"));
    DatabaseInitialiser.InitialiseDatabase(database);
    ExpectState(database, jobs: 1, plates: 16, brackets: 5);
    ExpectScalar(database, "SELECT Status FROM SerialisedUnits WHERE SerialNumber = '12345'", "OnHand");
});

await RunAsync("One successful PDF acknowledges its opaque message ID", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["provider/abc:XYZ"] = [Card("201", "job.PDF")];
    await Sync(database, mailbox, 1, 0, "provider/abc:XYZ");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Multiple PDFs with identical filenames use distinct paths and one acknowledgement", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["a"] = [Card("202"), new("notes.txt", []), Card("203")];
    await Sync(database, mailbox, 2, 0, "a");
    ExpectState(database, 2, 3, 5);
});

await RunAsync("Failed second PDF leaves message unread and first commit replays safely", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["b"] = [Card("204"), new("broken.pdf", [])];
    await Sync(database, mailbox, 0, 1);
    ExpectState(database, 1, 4, 5);

    var retry = new FakeMailbox();
    retry.Messages["b"] = [Card("204"), Card("205")];
    await Sync(database, retry, 2, 0, "b");
    ExpectState(database, 2, 3, 5);
});

await RunAsync("Missing PDFs remain unread", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["empty"] = [];
    mailbox.Messages["text"] = [new("readme.txt", []), new(null, [], "text/plain")];
    await Sync(database, mailbox, 0, 2);
    ExpectState(database, 0, 5, 5);
});

await RunAsync("Unnamed MIME PDF is processed safely", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["c"] = [new(null, Encoding.UTF8.GetBytes(Install("206")), "application/pdf")];
    await Sync(database, mailbox, 1, 0, "c");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Traversal and absolute attachment names never become paths", async database =>
{
    var target = Path.ChangeExtension(database, ".pdf");
    File.WriteAllText(target, "untouched");
    var mailbox = new FakeMailbox();
    mailbox.Messages["d"] = [Card("207", target), Card("208", "../../escape.pdf"), Card("209", @"..\escape.pdf")];
    await Sync(database, mailbox, 3, 0, "d");
    if (File.ReadAllText(target) != "untouched")
        throw new Exception("Sender-controlled path was written.");
    ExpectState(database, 3, 2, 5);
});

await RunAsync("Failed NSI message does not block the next message", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["assessment"] = [new("assessment.pdf", Encoding.UTF8.GetBytes(
        "Work Order ID: 210\nJob Type: NSI Assessment"))];
    mailbox.Messages["install"] = [Card("210")];
    await Sync(database, mailbox, 1, 1, "install");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Different providers share Work Order identity even when message IDs change or repeat", async database =>
{
    var first = new FakeMailbox();
    first.Messages["42"] = [Card("211")];
    await Sync(database, first, 1, 0, "42");
    var second = new FakeMailbox();
    second.Messages["other/001"] = [Card("211", "copy.pdf")];
    second.Messages["42"] = [Card("212")];
    await Sync(database, second, 2, 0, "other/001", "42");
    ExpectState(database, 2, 3, 5);
});

await RunAsync("Cancellation propagates, cleans up and disposes without acknowledgement", async database =>
{
    using var source = new CancellationTokenSource();
    var mailbox = new FakeMailbox();
    mailbox.Messages["cancel"] = [Card("213")];
    var logged = false;
    var service = new EmailHookService(() => mailbox, _ => logged = true);
    string? staged = null;
    try
    {
        await service.ProcessUnreadJobCardsAsync(path =>
        {
            staged = path;
            source.Cancel();
            return Task.CompletedTask;
        }, cancellationToken: source.Token);
        throw new Exception("Cancellation was swallowed.");
    }
    catch (OperationCanceledException ex) when (ex.CancellationToken == source.Token)
    {
        if (logged || mailbox.Attempts != 0 || !mailbox.Disposed || staged is null ||
            Directory.Exists(Path.GetDirectoryName(staged)))
            throw new Exception("Cancellation left an error, acknowledgement or resource behind.");
    }
    ExpectState(database, 0, 5, 5);
});

await RunAsync("Cancellation during retrieval reaches the caller without logging an error", async database =>
{
    using var source = new CancellationTokenSource();
    var mailbox = new FakeMailbox
    {
        OnFetch = token =>
        {
            source.Cancel();
            token.ThrowIfCancellationRequested();
        }
    };
    mailbox.Messages["fetch"] = [Card("214")];
    var logged = false;
    var service = new EmailHookService(() => mailbox, _ => logged = true);
    var processor = new JobCardProcessor(service, File.ReadAllText, database);
    try
    {
        await processor.RunSyncAsync(source.Token);
        throw new Exception("Retrieval cancellation was swallowed.");
    }
    catch (OperationCanceledException ex) when (ex.CancellationToken == source.Token)
    {
        if (!mailbox.Disposed || logged || mailbox.Attempts != 0)
            throw new Exception("Cancelled mailbox was not closed cleanly.");
    }
    if (mailbox.FetchToken is null)
        throw new Exception("Attachment retrieval was never reached.");
    if (mailbox.FetchToken != source.Token)
        throw new Exception("Attachment retrieval received the wrong cancellation token.");
    ExpectState(database, 0, 5, 5);
});

await RunAsync("Mailbox search failure propagates and disposes the session", async database =>
{
    var mailbox = new FakeMailbox { SearchFailure = new IOException("Search failed") };
    var service = new EmailHookService(() => mailbox, _ => throw new InvalidOperationException("Unexpected diagnostic."));
    try
    {
        await new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync();
        throw new Exception("Search failure was swallowed.");
    }
    catch (IOException ex) when (ex.Message == "Search failed")
    {
        if (!mailbox.Disposed || mailbox.Attempts != 0)
            throw new Exception("Failed search left an open session or acknowledged a message.");
    }
    ExpectState(database, 0, 5, 5);
});

await Run("Task 02 hardware fingerprint remains compatible with 6815808", database =>
{
    // Persisted by the first regression case in 6815808, read from its disposable SQLite ledger.
    const string historical = "323342E1A163D8A298F49169BDE91E2DEC53F2C7220A8876B3B876C140C1F099";
    SeedOdu(database);
    Process(database, Install("001-EX", "S12345"));
    ExpectScalar(database, "SELECT StockEffectsFingerprint FROM ProcessedJobs WHERE WorkOrderId = '001-EX'", historical);
    ExpectState(database, 1, 4, 4);
});

await RunAsync("Retrieval cancellation survives mailbox disposal failure", async database =>
{
    using var source = new CancellationTokenSource();
    var cancellation = new OperationCanceledException(source.Token);
    var disposal = new IOException("Disposal failed");
    var mailbox = new FakeMailbox
    {
        OnFetch = _ => { source.Cancel(); throw cancellation; },
        DisposalFailure = disposal
    };
    mailbox.Messages["cancel"] = [Card("215")];
    var diagnostics = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => mailbox, diagnostics.Add);
    var sync = new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync(source.Token);
    await ExpectOriginal(sync, cancellation, nameof(FakeMailbox.GetAttachmentsAsync));
    if (!sync.IsCanceled || mailbox.FetchToken != source.Token || mailbox.Attempts != 0 ||
        mailbox.DisposalCount != 1 || diagnostics.Single().Operation != SyncOperation.MailboxDisposal)
        throw new Exception("Cancellation, disposal or secondary diagnostics were lost.");
    ExpectState(database, 0, 5, 5);
});

await RunAsync("Search failure survives disposal and diagnostic failures", async database =>
{
    var search = new IOException("Search failed");
    var disposal = new IOException("Disposal failed");
    var mailbox = new FakeMailbox { SearchFailure = search, DisposalFailure = disposal };
    var service = new EmailHookService(() => mailbox, _ => throw new IOException("Logger unavailable"));
    var fallback = await CaptureStandardError(async () =>
    {
        var sync = new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync();
        await ExpectOriginal(sync, search, nameof(FakeMailbox.GetUnreadJobCardIdsAsync));
    });
    if (mailbox.DisposalCount != 1 || !fallback.Contains(nameof(SyncOperation.MailboxDisposal)) || !fallback.Contains("diagnostic logger failed"))
        throw new Exception("Secondary disposal and logging failures were not observable.");
    ExpectState(database, 0, 5, 5);
});

await RunAsync("Standalone disposal failure surfaces after successful acknowledgement", async database =>
{
    var disposal = new IOException("Disposal failed");
    var mailbox = new FakeMailbox { DisposalFailure = disposal };
    mailbox.Messages["done"] = [Card("216")];
    var service = new EmailHookService(() => mailbox, _ => { });
    await ExpectOriginal(new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync(), disposal);
    if (mailbox.DisposalCount != 1 || !mailbox.Acknowledged.SequenceEqual(["done"]))
        throw new Exception("Expected successful acknowledgement before disposal.");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("PDF failure and secondary cleanup failure retain their attachment ordinal", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["pair"] = [Card("217"), Card("218")];
    var diagnostics = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => mailbox, diagnostics.Add);
    var processing = new InvalidDataException("Extraction failed");
    var extracted = 0;
    string ExtractWithFailure(string path)
    {
        if (++extracted == 1)
            return File.ReadAllText(path);
        // Make the coordinator's delete fail deterministically without relying on open file handles.
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        throw processing;
    }

    var result = await new JobCardProcessor(service, ExtractWithFailure, database).RunSyncAsync();
    if (result != (0, 1) || mailbox.Attempts != 0 || diagnostics.Count != 2 ||
        !diagnostics.All(d => d.MessageOrdinal == 1 && d.AttachmentOrdinal == 2 && d.CorrelationId == diagnostics[0].CorrelationId) ||
        !diagnostics.Any(d => d.Operation == SyncOperation.TemporaryCleanup && d.Category == SyncFailureCategory.LocalIo) ||
        !diagnostics.Any(d => d.Operation == SyncOperation.PdfProcessing && d.Category == SyncFailureCategory.InvalidData) ||
        processing.StackTrace?.Contains(nameof(ExtractWithFailure)) != true)
        throw new Exception("Missing original PDF failure, stack, ordinal or secondary cleanup diagnostic.");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Standalone temporary cleanup failure prevents acknowledgement", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["cleanup"] = [Card("219")];
    var diagnostics = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => mailbox, diagnostics.Add);
    var result = await service.ProcessUnreadJobCardsAsync(path =>
    {
        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        return Task.CompletedTask;
    });
    if (result != (0, 1) || mailbox.Attempts != 0 || diagnostics.Single() is not
        { Operation: SyncOperation.TemporaryCleanup, Category: SyncFailureCategory.LocalIo, MessageOrdinal: 1, AttachmentOrdinal: 1 })
        throw new Exception("Standalone cleanup failure was lost.");
    ExpectState(database, 0, 5, 5);
});

await RunAsync("Logging failure preserves both diagnostics and permits the next message", async database =>
{
    var mailbox = new FakeMailbox();
    mailbox.Messages["empty"] = [];
    mailbox.Messages["next"] = [Card("220")];
    var service = new EmailHookService(() => mailbox, _ => throw new IOException("Log write failed"));
    var fallback = await CaptureStandardError(async () =>
    {
        var result = await new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync();
        if (result != (1, 1) || !mailbox.Acknowledged.SequenceEqual(["next"]))
            throw new Exception("Logging failure disrupted the next message.");
    });
    if (!fallback.Contains("MessageOrdinal = 1") || !fallback.Contains(nameof(SyncOperation.MissingPdf)) || !fallback.Contains("diagnostic logger failed"))
        throw new Exception("Fallback diagnostics lost the processing or logging failure.");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Cancellation after stock commit prevents acknowledgement", async database =>
{
    using var source = new CancellationTokenSource();
    var mailbox = new FakeMailbox();
    mailbox.Messages["before"] = [Card("221")];
    var diagnostics = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => mailbox, diagnostics.Add);
    var sync = service.ProcessUnreadJobCardsAsync(path =>
    {
        Process(database, File.ReadAllText(path));
        source.Cancel();
        return Task.CompletedTask;
    }, cancellationToken: source.Token);
    try
    {
        await sync;
        throw new Exception("Cancellation before acknowledgement was ignored.");
    }
    catch (OperationCanceledException ex) when (ex.CancellationToken == source.Token)
    {
        if (mailbox.Attempts != 0 || mailbox.DisposalCount != 1 || diagnostics.Count != 0)
            throw new Exception("Unexpected acknowledgement, log entry or disposal count.");
    }
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Provider cancellation during acknowledgement propagates and replay is safe", async database =>
{
    using var source = new CancellationTokenSource();
    var cancellation = new OperationCanceledException(source.Token);
    CancellationToken? received = null;
    var mailbox = new FakeMailbox
    {
        OnAcknowledge = token => { received = token; source.Cancel(); throw cancellation; }
    };
    mailbox.Messages["uncertain"] = [Card("222")];
    var diagnostics = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => mailbox, diagnostics.Add);
    var sync = new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync(source.Token);
    await ExpectOriginal(sync, cancellation, nameof(FakeMailbox.MarkAsReadAsync));
    if (!sync.IsCanceled || received != source.Token || mailbox.Attempts != 1 ||
        mailbox.DisposalCount != 1 || diagnostics.Count != 0)
        throw new Exception("Unexpected acknowledgement cancellation behaviour.");
    ExpectState(database, 1, 4, 5);

    var retry = new FakeMailbox();
    retry.Messages["uncertain"] = [Card("222")];
    await Sync(database, retry, 1, 0, "uncertain");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Successful final acknowledgement wins concurrent cancellation", async database =>
{
    using var source = new CancellationTokenSource();
    var mailbox = new FakeMailbox { OnAcknowledge = _ => source.Cancel() };
    mailbox.Messages["last"] = [Card("223")];
    var service = new EmailHookService(() => mailbox, _ => { });
    var result = await new JobCardProcessor(service, File.ReadAllText, database).RunSyncAsync(source.Token);
    if (!source.IsCancellationRequested || result != (1, 0) ||
        !mailbox.Acknowledged.SequenceEqual(["last"]) || mailbox.DisposalCount != 1)
        throw new Exception("Successful final acknowledgement was lost.");
    ExpectState(database, 1, 4, 5);
});

await RunAsync("Repeated sync on one processor creates and disposes one mailbox per run", async database =>
{
    var first = new FakeMailbox();
    first.Messages["one"] = [Card("224")];
    var second = new FakeMailbox();
    second.Messages["two"] = [Card("225")];
    var sessions = new Queue<FakeMailbox>([first, second]);
    var diagnostics = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => sessions.Dequeue(), diagnostics.Add);
    var processor = new JobCardProcessor(service, File.ReadAllText, database);
    if (await processor.RunSyncAsync() != (1, 0) || sessions.Count != 1 ||
        first.DisposalCount != 1 || !first.Acknowledged.SequenceEqual(["one"]) || second.Disposed)
        throw new Exception("Unexpected first session lifetime.");
    ExpectState(database, 1, 4, 5);
    if (await processor.RunSyncAsync() != (1, 0) || sessions.Count != 0 || diagnostics.Count != 0 ||
        first.DisposalCount != 1 || second.DisposalCount != 1 || !second.Acknowledged.SequenceEqual(["two"]))
        throw new Exception("Unexpected second session lifetime.");
    ExpectState(database, 2, 3, 5);
});

static async Task ExpectOriginal(Task operation, Exception expected, string? origin = null)
{
    try
    {
        await operation;
    }
    catch (Exception actual) when (ReferenceEquals(actual, expected))
    {
        if (origin is not null && actual.StackTrace?.Contains(origin) != true)
            throw new Exception($"Original stack frame {origin} missing.", actual);
        return;
    }
    throw new Exception($"Expected original exception: {expected.Message}");
}

static async Task<string> CaptureStandardError(Func<Task> action)
{
    var original = Console.Error;
    using var capture = new StringWriter();
    try
    {
        Console.SetError(capture);
        await action();
        return capture.ToString();
    }
    finally
    {
        Console.SetError(original);
    }
}

static JobCardAttachment Card(string id, string name = "job.pdf") =>
    new(name, Encoding.UTF8.GetBytes(Install(id)));

static async Task Sync(string database, FakeMailbox mailbox, int processed, int errors, params string[] acknowledged)
{
    var paths = new HashSet<string>();
    var failures = new List<SyncDiagnostic>();
    var service = new EmailHookService(() => mailbox, failures.Add);
    // Substitute synthetic text for PdfPig only. Use the real coordinator, parser and stock transaction.
    var processor = new JobCardProcessor(service, path =>
    {
        if (!paths.Add(path) || Path.GetFileName(path) != "card.pdf" ||
            !Path.GetFileName(Path.GetDirectoryName(path))!.StartsWith("nbn-job-", StringComparison.Ordinal))
            throw new Exception($"Unexpected or reused staging path: {path}");
        return File.ReadAllText(path);
    }, database);

    var result = await processor.RunSyncAsync();
    if (result != (processed, errors) || failures.Count != errors ||
        !mailbox.Acknowledged.SequenceEqual(acknowledged) || !mailbox.Disposed ||
        paths.Any(path => Directory.Exists(Path.GetDirectoryName(path))))
        throw new Exception($"Unexpected sync result {result}, acknowledgement or cleanup failure. {failures.FirstOrDefault()}");
}

await CredentialTests.RunAsync();
await SecurityTests.RunAsync();
await DiagnosticTests.RunAsync();
MicrosoftSignInTests.Run();

static Task Run(string name, Action<string> test) => RunAsync(name, database =>
{
    test(database);
    return Task.CompletedTask;
});

static async Task RunAsync(string name, Func<string, Task> test)
{
    var directory = Directory.CreateTempSubdirectory("nbn-stock-regression-");
    try
    {
        var database = Path.Combine(directory.FullName, "stock.db");
        DatabaseInitialiser.InitialiseDatabase(database);
        Execute(database, """
            UPDATE StockItems SET Quantity = 5
            WHERE Name IN ('Cat 5e Wallplate', 'Cat 6 Wallplate', 'ODU Mounting Bracket');
            """);
        await test(database);
        Console.WriteLine($"PASS {name}");
    }
    finally
    {
        SqliteConnection.ClearAllPools();
        directory.Delete(recursive: true);
    }
}

static string Install(string id, string? serial = null)
{
    var card = $"Work Order ID:\n{id}\nJob Type: WNTD Install";
    return serial is null ? card : $"{card}\nODU Serial Number Barcode Installed: {serial}";
}

static void Assess(string database, string id) =>
    ExpectFailure(() => Process(database, $"""
        Work Order ID: {id}
        Job Type: NSI Assessment
        ODU Serial Number Barcode Installed:
        IDU Serial Number Barcode Installed:
        Comments
        """),
        "no stock or e-waste actions");

static void Process(string database, string text, string fileName = "fixture.pdf") =>
    JobCardProcessor.ProcessJobCardText(text, database, fileName);

static void SeedOdu(string database) => Execute(database, """
    INSERT INTO SerialisedUnits (StockItemId, SerialNumber, Status, LastUpdatedUtc)
    SELECT Id, '12345', 'OnHand', datetime('now') FROM StockItems WHERE Name = 'Outdoor Unit (ODU)';
    """);

static void ExpectState(string database, long jobs, long plates, long brackets)
{
    ExpectScalar(database, "SELECT COUNT(*) FROM ProcessedJobs", jobs);
    ExpectScalar(database, "SELECT Quantity FROM StockItems WHERE Name = 'Cat 5e Wallplate'", plates);
    ExpectScalar(database, "SELECT Quantity FROM StockItems WHERE Name = 'ODU Mounting Bracket'", brackets);
}

static void ExpectScalar(string database, string sql, object expected)
{
    using var connection = new SqliteConnection($"Data Source={database}");
    connection.Open();
    using var command = new SqliteCommand(sql, connection);
    var actual = command.ExecuteScalar();
    if (!Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual} for {sql}");
}

static void Execute(string database, string sql)
{
    using var connection = new SqliteConnection($"Data Source={database}");
    connection.Open();
    using var command = new SqliteCommand(sql, connection);
    command.ExecuteNonQuery();
}

static void ExpectFailure(Action action, string message)
{
    try
    {
        action();
    }
    catch (Exception exception) when (exception.Message.Contains(message, StringComparison.Ordinal))
    {
        return;
    }

    throw new Exception($"Expected failure containing '{message}'.");
}
