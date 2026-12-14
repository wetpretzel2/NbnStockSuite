using Microsoft.Data.Sqlite;
using NbnStock.Core.Data;
using NbnStock.Core.Services;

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
    Task ProcessAttachment(string file)
    {
        Process(database, Install("103"), file);
        return Task.CompletedTask;
    }

    try
    {
        await EmailHookService.ProcessAttachmentsAndAcknowledgeAsync(
            ["original.pdf"], ProcessAttachment, () => throw new IOException("Mailbox unavailable"));
        throw new Exception("Expected mailbox acknowledgement to fail.");
    }
    catch (IOException exception) when (exception.Message == "Mailbox unavailable")
    {
        ExpectState(database, jobs: 1, plates: 4, brackets: 5);
    }

    var acknowledged = false;
    await EmailHookService.ProcessAttachmentsAndAcknowledgeAsync(["renamed.pdf"], ProcessAttachment, () =>
    {
        acknowledged = true;
        return Task.CompletedTask;
    });
    if (!acknowledged)
        throw new Exception("Replay was not acknowledged.");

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
