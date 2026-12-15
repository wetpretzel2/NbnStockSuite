namespace NbnStock.Windows.Services;

internal sealed class MicrosoftSignIn<TClient> where TClient : class
{
    private TClient? _pca;
    private bool _signedInHere;

    public TClient GetOrInitialize(Func<TClient> createClient, Action<TClient> initializeProtectedCache)
    {
        if (_pca is not null)
            return _pca;

        var candidate = createClient();
        initializeProtectedCache(candidate);
        _pca = candidate;
        return candidate;
    }

    public string Succeeded()
    {
        _signedInHere = true;
        return "Signed in with Microsoft.";
    }

    public string Cancelled() => _signedInHere
        ? "Sign-in cancelled. Previous sign-in retained."
        : "Microsoft sign-in cancelled.";

    public string Failed() => _signedInHere
        ? "New sign-in failed. Previous sign-in will be checked during sync."
        : "Microsoft sign-in could not be completed.";
}
