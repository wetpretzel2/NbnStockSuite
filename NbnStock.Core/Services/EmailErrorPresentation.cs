namespace NbnStock.Core.Services;

public enum EmailErrorOperation
{
    MicrosoftSignIn,
    MicrosoftTokenAcquisition,
    Sync
}

public static class EmailErrorPresentation
{
    public static string MessageFor(EmailErrorOperation operation) => operation switch
    {
        EmailErrorOperation.MicrosoftSignIn =>
            "Microsoft sign-in failed. Check connectivity and try again from Email Settings.",
        EmailErrorOperation.MicrosoftTokenAcquisition =>
            "Could not check your Microsoft session. Check connectivity or sign in again from Email Settings.",
        _ => "Could not sync job cards. Check your connection and email settings, then retry."
    };
}
