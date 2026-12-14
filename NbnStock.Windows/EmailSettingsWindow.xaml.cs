using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Identity.Client;
using NbnStock.Core.Services;
using NbnStock.Windows.Services;

namespace NbnStock.Windows;

public partial class EmailSettingsWindow : Window
{
    private const string CacheFileName = "msal_cache.bin";

    private const string ClientId = "3688d358-a23c-4142-98ed-783ee491edb6";
    private const string TenantId = "common";
    private readonly string[] _scopes = new[] { "https://outlook.office.com/IMAP.AccessAsUser.All", "offline_access" };
    private readonly WindowsCredentialVault _vault = new();

    private IPublicClientApplication _pca;
    private bool _recoveryRequired;
    private bool _loadFailed;

    public EmailSettingsWindow()
    {
        InitializeComponent();
        LoadCurrentSettings();
    }

    private async Task InitializeAuth()
    {
        if (_pca != null) return;

        _pca = PublicClientApplicationBuilder.Create(ClientId)
            .WithAuthority(AzureCloudInstance.AzurePublic, TenantId)
            .WithDefaultRedirectUri()
            .Build();

        var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NbnStockSuite");
        if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
        var cacheFilePath = Path.Combine(cacheDir, CacheFileName);

        // Wire up the token cache storage events correctly
        _pca.UserTokenCache.SetBeforeAccess(args =>
        {
            if (File.Exists(cacheFilePath))
                try
                {
                    var encryptedData = File.ReadAllBytes(cacheFilePath);
                    var decryptedData = ProtectedData.Unprotect(
                        encryptedData,
                        null,
                        DataProtectionScope.CurrentUser);

                    args.TokenCache.DeserializeMsalV3(decryptedData);
                }
                catch (Exception)
                {
                    File.Delete(cacheFilePath); // Wipe corrupted cache file safely if decryption fails
                }
        });

        _pca.UserTokenCache.SetAfterAccess(args =>
        {
            if (args.HasStateChanged)
            {
                var decryptedData = args.TokenCache.SerializeMsalV3();
                var encryptedData = ProtectedData.Protect(
                    decryptedData,
                    null,
                    DataProtectionScope.CurrentUser);

                File.WriteAllBytes(cacheFilePath, encryptedData);
            }
        });
    }

    private void LoadCurrentSettings()
    {
        EmailConfig? config;
        try
        {
            config = ConfigManager.LoadEmailConfig(_vault);
        }
        catch (EmailSettingsException ex)
        {
            _recoveryRequired = true;
            MessageBox.Show(ex.Message, "Email settings require recovery", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        catch (Exception)
        {
            _loadFailed = true;
            MessageBox.Show("Could not read or migrate email settings. Check the file and folder permissions.",
                "Email settings unavailable", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (config != null)
        {
            if (config.ProviderType == EmailProvider.GoogleWorkspace)
            {
                _loadFailed = true;
                MessageBox.Show("Google account settings cannot be edited in this version.");
                return;
            }
            TxtServer.Text = config.ImapServer;
            TxtPort.Text = config.Port.ToString();
            ChkUseSsl.IsChecked = config.UseSsl;
            TxtEmail.Text = config.Username;
            TxtPassword.Password = config.Password;

            ComboProvider.SelectedIndex = config.ProviderType == EmailProvider.Microsoft365 ? 0 : 1;
            if (config.ProviderType == EmailProvider.Microsoft365)
            {
                TxtTokenStatus.Text = "Microsoft sign-in will be checked during sync.";
                TxtTokenStatus.Foreground = Brushes.Gray;
            }
        }
    }

    private async void BtnSignInM365_Click(object sender, RoutedEventArgs e)
    {
        await InitializeAuth();

        BtnSignInM365.IsEnabled = false;
        BtnSignInM365.Content = "Authenticating...";

        try
        {
            var result = await _pca.AcquireTokenInteractive(_scopes).ExecuteAsync();

            TxtEmail.Text = result.Account.Username;

            TxtTokenStatus.Text = "Successfully Authenticated!";
            TxtTokenStatus.Foreground = new SolidColorBrush(Colors.Green);
        }
        catch (Exception)
        {
            MessageBox.Show("Microsoft sign-in failed. Check connectivity and try again.", "Authentication Error", MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            BtnSignInM365.IsEnabled = true;
            BtnSignInM365.Content = "Sign in with Microsoft";
        }
    }

    // Call this public method from your background Job Card / Email Hook Sync Service
    public async Task<string> GetTokenAsync()
    {
        await InitializeAuth();
        var accounts = await _pca.GetAccountsAsync();
        try
        {
            var result = await _pca.AcquireTokenSilent(_scopes, accounts.FirstOrDefault()).ExecuteAsync();
            return result.AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            return null;
        }
    }

    private void ComboProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ComboProvider.SelectedItem is ComboBoxItem item)
        {
            var isM365 = item.Tag?.ToString() == "Microsoft365";
            PanelModernAuth.Visibility = isM365 ? Visibility.Visible : Visibility.Collapsed;
            PanelBasicAuth.Visibility = isM365 ? Visibility.Collapsed : Visibility.Visible;

            if (isM365 && (string.IsNullOrEmpty(TxtServer.Text) || TxtServer.Text.Contains("gmail")))
            {
                TxtServer.Text = "outlook.office365.com";
                TxtPort.Text = "993";
                ChkUseSsl.IsChecked = true;
            }
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_loadFailed || ComboProvider.SelectedIndex is not (0 or 1))
        {
            MessageBox.Show("Reopen email settings after resolving any read errors and select a provider.");
            return;
        }
        if (int.TryParse(TxtPort.Text, out var port))
        {
            var newConfig = new EmailConfig
            {
                ProviderType = ComboProvider.SelectedIndex == 0 ? EmailProvider.Microsoft365 : EmailProvider.CustomImap,
                ImapServer = TxtServer.Text.Trim(),
                Port = port,
                UseSsl = ChkUseSsl.IsChecked ?? true,
                Username = TxtEmail.Text.Trim(),

                Password = ComboProvider.SelectedIndex == 0 ? string.Empty : TxtPassword.Password
            };

            try
            {
                if (_recoveryRequired)
                {
                    if (newConfig.ProviderType == EmailProvider.CustomImap && newConfig.Password.Length == 0)
                    {
                        MessageBox.Show("Enter a replacement IMAP password before recovering these settings.");
                        return;
                    }
                    if (MessageBox.Show("Replace the unreadable settings and discard the old protected password?",
                            "Confirm email recovery", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                            MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    ConfigManager.ReplaceUnreadableSettings(newConfig, _vault);
                }
                else ConfigManager.SaveEmailConfig(newConfig, _vault);
            }
            catch (EmailSettingsException ex)
            {
                MessageBox.Show(ex.Message, "Settings not saved", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            catch (Exception)
            {
                MessageBox.Show("Could not protect or save email settings. Check your profile and folder permissions.",
                    "Settings not saved", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            MessageBox.Show("Email settings saved securely.", "Settings Saved", MessageBoxButton.OK,
                MessageBoxImage.Information);
            DialogResult = true;
        }
        else
        {
            MessageBox.Show("Please enter a valid numeric Port.", "Invalid Port", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}