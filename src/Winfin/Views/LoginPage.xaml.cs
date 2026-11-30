using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.System;
using Winfin.Core;
using Winfin.Jellyfin;

namespace Winfin.Views;

public sealed partial class LoginPage : Page
{
    private static readonly TimeSpan QuickConnectLifetime = TimeSpan.FromMinutes(5);

    private PublicSystemInfo? _server;
    private Uri? _serverUri;
    private CancellationTokenSource? _qcCts;
    private bool _busy;

    public LoginPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ServerBox.Text = App.Settings.Current.ServerUrl ?? "";
        UserBox.Text = App.Settings.Current.UserName ?? "";
        ServerBox.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => App.DevReady("login"));
        // Developer hook: jump straight to the credentials step for screenshots.
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_LOGIN_SERVER") is { Length: > 0 } devServer)
        {
            ServerBox.Text = devServer;
            Connect_Click(this, new RoutedEventArgs());
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _qcCts?.Cancel();

    private void LogoImage_ImageFailed(object sender, ExceptionRoutedEventArgs e) => LogoImage.Visibility = Visibility.Collapsed;

    private void SetBusy(bool busy, string? connectLabel = null, string? signInLabel = null)
    {
        _busy = busy;
        ConnectButton.IsEnabled = SignInButton.IsEnabled = QuickConnectButton.IsEnabled = !busy;
        ServerBox.IsReadOnly = UserBox.IsReadOnly = busy;
        PasswordBox.IsEnabled = !busy;
        ConnectRing.IsActive = SignInRing.IsActive = busy;
        ConnectRing.Visibility = busy && connectLabel != null ? Visibility.Visible : Visibility.Collapsed;
        SignInRing.Visibility = busy && signInLabel != null ? Visibility.Visible : Visibility.Collapsed;
        ConnectText.Text = busy && connectLabel != null ? connectLabel : "Connect";
        SignInText.Text = busy && signInLabel != null ? signInLabel : "Sign in";
    }

    /// <summary>Shows the error right above <paramref name="before"/> (the action it's about), next to the fields.</summary>
    private void ShowError(string message, string? title = null, FrameworkElement? before = null)
    {
        before ??= LoginStep.Visibility == Visibility.Visible
            ? (QuickConnectPanel.Visibility == Visibility.Visible ? QuickConnectCancelButton : SignInButton)
            : ConnectButton;
        if (before.Parent is Panel host)
        {
            (ErrorBar.Parent as Panel)?.Children.Remove(ErrorBar);
            host.Children.Insert(host.Children.IndexOf(before), ErrorBar);
        }
        ErrorBar.Title = title ?? "";
        ErrorBar.Message = message;
        ErrorBar.Visibility = Visibility.Visible;
        ErrorBar.IsOpen = true;
    }

    // A closed InfoBar still takes up a row in the card, so it is collapsed whenever it is not showing.
    private void HideError()
    {
        ErrorBar.IsOpen = false;
        ErrorBar.Visibility = Visibility.Collapsed;
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ErrorBar.Visibility = Visibility.Collapsed;

    private void Field_TextChanged(object sender, TextChangedEventArgs e) => HideError();

    private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e) { if (!_busy) HideError(); }

    private void ServerBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; Connect_Click(sender, e); }
    }

    private void UserBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; PasswordBox.Focus(FocusState.Keyboard); }
    }

    private void PasswordBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { e.Handled = true; SignIn_Click(sender, e); }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (string.IsNullOrWhiteSpace(ServerBox.Text))
        {
            ShowError("Enter your server's address, for example jellyfin.example.com or 192.168.1.10:8096.", "Server address needed", ConnectButton);
            ServerBox.Focus(FocusState.Programmatic);
            return;
        }
        HideError();
        SetBusy(true, connectLabel: "Connecting…");
        var cts = _connectCts = new CancellationTokenSource();
        ConnectCancel.Visibility = Visibility.Visible;
        try
        {
            var (uri, info) = await App.Client.ResolveServerAsync(ServerBox.Text, cts.Token);
            _server = info;
            _serverUri = uri;
            App.Client.Configure(uri, null, null);
            HeadingText.Text = "Sign in";
            // Name plus the full address (custom port or path included), so it's clear which server this is.
            var address = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
            address += uri.AbsolutePath.TrimEnd('/');
            SubtitleText.Text = $"{info.ServerName} · {address}";
            ChangeServerLink.Content = "Use a different server";
            ServerStep.Visibility = Visibility.Collapsed;
            LoginStep.Visibility = Visibility.Visible;
            ShowCredentials();
            bool qc = false;
            try { qc = await App.Client.IsQuickConnectEnabledAsync(); } catch { }
            QuickConnectButton.Visibility = OrDivider.Visibility = qc ? Visibility.Visible : Visibility.Collapsed;
            (string.IsNullOrEmpty(UserBox.Text) ? (Control)UserBox : PasswordBox).Focus(FocusState.Programmatic);
            App.DevReady("login-signin");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            ServerBox.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            Log.Warn("Connect failed: " + ex.Message);
            ShowError("Check the address and that the server is running and reachable from this PC.", $"Couldn't reach a Jellyfin server at {ServerBox.Text.Trim()}", ConnectButton);
            ServerBox.Focus(FocusState.Programmatic);
            ServerBox.SelectAll();
        }
        finally
        {
            ConnectCancel.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    private CancellationTokenSource? _connectCts;

    /// <summary>Trying https, http and port 8096 can take a while on a wrong address: let people stop and fix it.</summary>
    private void ConnectCancel_Click(object sender, RoutedEventArgs e) => _connectCts?.Cancel();

    private void ChangeServer_Click(object sender, RoutedEventArgs e)
    {
        _qcCts?.Cancel();
        HideError();
        LoginStep.Visibility = Visibility.Collapsed;
        ServerStep.Visibility = Visibility.Visible;
        HeadingText.Text = "Welcome to Winfin";
        SubtitleText.Text = "Connect to your Jellyfin server to get started.";
        ServerBox.Focus(FocusState.Programmatic);
        ServerBox.SelectAll();
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (string.IsNullOrWhiteSpace(UserBox.Text))
        {
            ShowError("Enter the username of your Jellyfin account.", "Username needed", SignInButton);
            UserBox.Focus(FocusState.Programmatic);
            return;
        }
        HideError();
        SetBusy(true, signInLabel: "Signing in…");
        try
        {
            var res = await App.Client.AuthenticateAsync(UserBox.Text.Trim(), PasswordBox.Password);
            await CompleteAsync(res);
        }
        catch (JellyfinException ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            ShowError("Check your username and password and try again.", "Wrong username or password", SignInButton);
            PasswordBox.SelectAll();
            PasswordBox.Focus(FocusState.Programmatic);
        }
        catch (Exception ex) { ShowError(ex.Message, "Couldn't sign in", SignInButton); }
        finally { SetBusy(false); }
    }

    // ------------------------------------------------------------------ Quick Connect

    private void ShowCredentials()
    {
        QuickConnectPanel.Visibility = Visibility.Collapsed;
        CredentialsPanel.Visibility = Visibility.Visible;
        ChangeServerLink.Visibility = Visibility.Visible;
    }

    private void CancelQuickConnect_Click(object sender, RoutedEventArgs e)
    {
        _qcCts?.Cancel();
        ShowCredentials();
        (string.IsNullOrEmpty(UserBox.Text) ? (Control)UserBox : PasswordBox).Focus(FocusState.Programmatic);
    }

    private async void QuickConnect_Click(object sender, RoutedEventArgs e)
    {
        _qcCts?.Cancel();
        var cts = _qcCts = new CancellationTokenSource();
        HideError();
        QuickConnectButton.IsEnabled = QuickConnectRetryButton.IsEnabled = false;
        try
        {
            var qc = await App.Client.QuickConnectInitiateAsync(cts.Token);
            QuickConnectCode.Text = qc.Code;
            CredentialsPanel.Visibility = Visibility.Collapsed;
            ChangeServerLink.Visibility = Visibility.Collapsed;
            QuickConnectPanel.Visibility = Visibility.Visible;
            QuickConnectInstructions.Text = "Enter this code on the Quick Connect page of any device where you're signed in to Jellyfin.";
            QuickConnectWaiting.Visibility = Visibility.Visible;
            QuickConnectRetryButton.Visibility = Visibility.Collapsed;
            CopyCodeButton.IsEnabled = OpenPageButton.IsEnabled = true;

            // Nothing happens behind the user's back: the code is shown, and copying it or opening the browser are
            // their choice via the two buttons.
            CopyCodeText.Text = "Copy code";
            QuickConnectStatus.Text = "On another device, open Jellyfin and go to your profile → Quick Connect, or use \u201cOpen Quick Connect page\u201d.";
            QuickConnectStatus.Visibility = Visibility.Visible;
            CopyCodeButton.Focus(FocusState.Programmatic);
            AnnounceQuickConnect($"Quick Connect code {string.Join(" ", qc.Code?.ToCharArray() ?? [])}. Waiting for approval.");

            var expires = DateTime.UtcNow + QuickConnectLifetime;
            while (!cts.IsCancellationRequested)
            {
                if (DateTime.UtcNow >= expires) { ShowQuickConnectExpired(); return; }
                await Task.Delay(2500, cts.Token);
                var state = await App.Client.QuickConnectStateAsync(qc.Secret!, cts.Token);
                if (state.Authenticated)
                {
                    var res = await App.Client.AuthenticateWithQuickConnectAsync(qc.Secret!, cts.Token);
                    await CompleteAsync(res);
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowCredentials();
            ShowError(ex.Message, "Quick Connect didn't work");
        }
        finally { QuickConnectButton.IsEnabled = QuickConnectRetryButton.IsEnabled = true; }
    }

    private void AnnounceQuickConnect(string text)
    {
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(QuickConnectPanel)
                   ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(QuickConnectPanel);
        peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
            Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, text, "quickconnect");
    }

    private void ShowQuickConnectExpired()
    {
        AnnounceQuickConnect("The Quick Connect code expired. Get a new code to try again.");
        QuickConnectInstructions.Text = "This code has expired. Get a new one to try again.";
        QuickConnectStatus.Visibility = Visibility.Collapsed;
        QuickConnectWaiting.Visibility = Visibility.Collapsed;
        QuickConnectRetryButton.Visibility = Visibility.Visible;
        CopyCodeButton.IsEnabled = OpenPageButton.IsEnabled = false;
        QuickConnectRetryButton.Focus(FocusState.Programmatic);
    }

    private bool CopyQuickConnectCode()
    {
        if (string.IsNullOrEmpty(QuickConnectCode.Text)) return false;
        try
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(QuickConnectCode.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            CopyCodeText.Text = "Copied";
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Copying Quick Connect code failed: " + ex.Message);
            CopyCodeText.Text = "Copy code";
            return false;
        }
    }

    /// <summary>Opens the server's web UI on its Quick Connect page (Jellyfin web route <c>/web/#/quickconnect</c>).</summary>
    private bool OpenQuickConnectPage()
    {
        if (_serverUri == null) return false;
        try
        {
            var url = new Uri(_serverUri, "web/#/quickconnect").ToString();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Opening Quick Connect page failed: " + ex.Message);
            return false;
        }
    }

    private void CopyQuickConnectCode_Click(object sender, RoutedEventArgs e)
    {
        if (!CopyQuickConnectCode()) ShowError("Select the code and copy it with Ctrl+C instead.", "Couldn't copy the code", QuickConnectCancelButton);
    }

    private void OpenQuickConnectPage_Click(object sender, RoutedEventArgs e)
    {
        if (!OpenQuickConnectPage()) ShowError($"Open {_serverUri}web/#/quickconnect in your browser.", "Couldn't open the browser", QuickConnectCancelButton);
    }

    private async Task CompleteAsync(AuthenticationResult res)
    {
        var s = App.Settings.Current;
        s.ServerUrl = _serverUri!.ToString();
        s.ServerId = res.ServerId ?? _server?.Id;
        s.ServerName = _server?.ServerName;
        s.UserId = res.User?.Id;
        s.UserName = res.User?.Name;

        // First sign-in: seed language preferences from the Jellyfin profile if the user set any there.
        var cfg = res.User?.Configuration;
        if (cfg != null && !s.SeriesTracks.Any())
        {
            if (!string.IsNullOrWhiteSpace(cfg.AudioLanguagePreference)) s.AudioLanguages = [Languages.Normalize(cfg.AudioLanguagePreference), .. s.AudioLanguages.Where(l => !Languages.Same(l, cfg.AudioLanguagePreference))];
            if (!string.IsNullOrWhiteSpace(cfg.SubtitleLanguagePreference)) s.SubtitleLanguages = [Languages.Normalize(cfg.SubtitleLanguagePreference), .. s.SubtitleLanguages.Where(l => !Languages.Same(l, cfg.SubtitleLanguagePreference))];
        }

        Secrets.Set(Secrets.JellyfinToken(s.ServerId!, s.UserId!), res.AccessToken);
        App.Settings.SaveNow();
        try { await App.Client.ReportCapabilitiesAsync(); } catch { }
        App.Window.SignedIn();
    }
}
