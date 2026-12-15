using System.Text.RegularExpressions;
using NbnStock.Windows.Services;

internal static class MicrosoftSignInTests
{
    public static void Run()
    {
        CheckInitializationRetry();
        CheckSignInStatus();
        CheckWpfSourceBoundary();
    }

    private static void CheckInitializationRetry()
    {
        var signIn = new MicrosoftSignIn<List<string>>();
        var candidates = new List<List<string>>();
        List<string> CreateClient()
        {
            var candidate = new List<string>();
            candidates.Add(candidate);
            return candidate;
        }

        var setupFailure = new IOException("Synthetic failure after first registration.");
        try
        {
            signIn.GetOrInitialize(CreateClient, candidate =>
            {
                candidate.Add("before");
                throw setupFailure;
            });
            throw new Exception("Microsoft cache initialization swallowed the setup failure.");
        }
        catch (IOException error) when (ReferenceEquals(error, setupFailure)) { }

        var ready = signIn.GetOrInitialize(CreateClient, candidate =>
        {
            candidate.Add("before");
            candidate.Add("after");
        });
        if (candidates.Count != 2 || ReferenceEquals(ready, candidates[0]) || !ReferenceEquals(ready, candidates[1]) ||
            !ready.SequenceEqual(["before", "after"]) || !candidates[0].SequenceEqual(["before"]))
            throw new Exception("Same-instance retry reused a partially initialized client.");
        var reused = signIn.GetOrInitialize(
            () => throw new Exception("An initialized client was rebuilt."),
            _ => throw new Exception("Cache hooks were registered twice."));
        if (!ReferenceEquals(ready, reused))
            throw new Exception("Ready Microsoft client was not reused.");
        Console.WriteLine("PASS Same-instance Microsoft cache initialization retries after partial registration");
    }

    private static void CheckSignInStatus()
    {
        var signIn = new MicrosoftSignIn<object>();
        if (signIn.Cancelled() != "Microsoft sign-in cancelled." ||
            signIn.Failed() != "Microsoft sign-in could not be completed." ||
            signIn.Succeeded() != "Signed in with Microsoft." ||
            signIn.Cancelled() != "Sign-in cancelled. Previous sign-in retained." ||
            signIn.Failed() != "New sign-in failed. Previous sign-in will be checked during sync." ||
            signIn.Cancelled() != "Sign-in cancelled. Previous sign-in retained." ||
            new MicrosoftSignIn<object>().Cancelled() != "Microsoft sign-in cancelled.")
            throw new Exception("Microsoft sign-in status did not reflect failure, cancellation or prior success.");
        Console.WriteLine("PASS Microsoft sign-in status distinguishes cancellation and preserves prior success");
    }

    private static void CheckWpfSourceBoundary()
    {
        // Check the actual handler sources embedded by the build. Native WPF execution is a separate check.
        var main = ReadSource("Wpf.MainWindow");
        var sync = Method(main, "BtnSyncJobCards_Click");
        RequirePattern(sync, @"catch\s*\(Exception\)\s*\{\s*MessageBox\.Show\(EmailErrorPresentation\.MessageFor\(operation\),[^;]+;\s*\}\s*finally",
            "WPF sync handler bypassed fixed error presentation.");
        RequirePattern(sync, @"catch\s*\(OperationCanceledException\)\s*\{\s*(?://[^\r\n]*\s*)?\}\s*catch",
            "WPF sync handler lost its separate cancellation path.");
        RequirePattern(sync, @"finally\s*\{\s*BtnSyncJobCards\.IsEnabled = true;\s*BtnSyncJobCards\.Content = ""Sync Job Cards"";",
            "WPF sync button recovery was removed.");

        var settings = ReadSource("Wpf.EmailSettingsWindow");
        var signIn = Method(settings, "BtnSignInM365_Click");
        RequirePattern(signIn, @"catch\s*\(Exception\)\s*\{\s*SetSignInStatus\(_signIn\.Failed\(\), Brushes\.Gray\);\s*MessageBox\.Show\(EmailErrorPresentation\.MessageFor\(EmailErrorOperation\.MicrosoftSignIn\),[^;]+;\s*\}\s*finally",
            "WPF sign-in handler bypassed fixed error presentation or status.");
        RequirePattern(signIn, @"when\s*\(error is OperationCanceledException\s*\|\|\s*error is MsalClientException\s*\{ ErrorCode: MsalError\.AuthenticationCanceledError \}\)\s*\{\s*SetSignInStatus\(_signIn\.Cancelled\(\), Brushes\.Gray\);\s*\}",
            "MSAL or task cancellation no longer takes the fixed status path.");
        RequirePattern(signIn, @"finally\s*\{\s*BtnSignInM365\.IsEnabled = true;\s*BtnSignInM365\.Content = ""Sign in with Microsoft"";",
            "WPF Microsoft sign-in button recovery was removed.");
        RequirePattern(Method(settings, "InitializeAuth"),
            @"_signIn\.GetOrInitialize\(CreateClient, InitializeProtectedCache\);",
            "WPF no longer uses the retryable Microsoft client initialization boundary.");
        Console.WriteLine("PASS WPF handler source uses fixed email presentation and cancellation paths");
    }

    private static string ReadSource(string resource)
    {
        using var stream = typeof(MicrosoftSignInTests).Assembly.GetManifestResourceStream(resource)
            ?? throw new Exception($"Missing WPF source resource {resource}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Method(string source, string name)
    {
        var match = Regex.Match(source, $@"(?m)^    (?:private|public) [^\r\n]*\b{name}\(");
        if (!match.Success)
            throw new Exception($"Missing WPF boundary {name}.");
        var body = source[(match.Index + match.Length)..];
        var next = Regex.Match(body, @"(?m)^    (?:private|public) ");
        return next.Success ? body[..next.Index] : body;
    }

    private static void RequirePattern(string source, string pattern, string failure)
    {
        if (!Regex.IsMatch(source, pattern))
            throw new Exception(failure);
    }
}
