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
    private PublicSystemInfo? _server;
    private Uri? _serverUri;
    private CancellationTokenSource? _qcCts;

    public LoginPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        ServerBox.Text = App.Settings.Current.ServerUrl ?? "";
        UserBox.Text = App.Settings.Current.UserName ?? "";
        ServerBox.Focus(FocusState.Programmatic);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _qcCts?.Cancel();

    private void SetBusy(bool busy)
    {
        Busy.IsActive = busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ConnectButton.IsEnabled = SignInButton.IsEnabled = QuickConnectButton.IsEnabled = !busy;
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void ServerBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) Connect_Click(sender, e);
    }

    private void PasswordBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) SignIn_Click(sender, e);
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ServerBox.Text)) return;
        ErrorBar.IsOpen = false;
        SetBusy(true);
        try
        {
            var (uri, info) = await App.Client.ResolveServerAsync(ServerBox.Text);
            _server = info;
            _serverUri = uri;
            App.Client.Configure(uri, null, null);
            SubtitleText.Text = $"Sign in to {info.ServerName} (Jellyfin {info.Version})";
            ServerStep.Visibility = Visibility.Collapsed;
            LoginStep.Visibility = Visibility.Visible;
            QuickConnectButton.Visibility = await App.Client.IsQuickConnectEnabledAsync() ? Visibility.Visible : Visibility.Collapsed;
            (string.IsNullOrEmpty(UserBox.Text) ? (Control)UserBox : PasswordBox).Focus(FocusState.Programmatic);
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { SetBusy(false); }
    }

    private void ChangeServer_Click(object sender, RoutedEventArgs e)
    {
        _qcCts?.Cancel();
        QuickConnectPanel.Visibility = Visibility.Collapsed;
        LoginStep.Visibility = Visibility.Collapsed;
        ServerStep.Visibility = Visibility.Visible;
        SubtitleText.Text = "Connect to your Jellyfin server";
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(UserBox.Text)) return;
        ErrorBar.IsOpen = false;
        SetBusy(true);
        try
        {
            var res = await App.Client.AuthenticateAsync(UserBox.Text.Trim(), PasswordBox.Password);
            await CompleteAsync(res);
        }
        catch (JellyfinException ex) when (ex.Status == System.Net.HttpStatusCode.Unauthorized)
        {
            ShowError("Wrong username or password.");
        }
        catch (Exception ex) { ShowError(ex.Message); }
        finally { SetBusy(false); }
    }

    private async void QuickConnect_Click(object sender, RoutedEventArgs e)
    {
        _qcCts?.Cancel();
        var cts = _qcCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        ErrorBar.IsOpen = false;
        try
        {
            var qc = await App.Client.QuickConnectInitiateAsync(cts.Token);
            QuickConnectCode.Text = qc.Code;
            QuickConnectPanel.Visibility = Visibility.Visible;
            CopyQuickConnectCode();
            OpenQuickConnectPage();
            while (!cts.IsCancellationRequested)
            {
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
        catch (Exception ex) { ShowError(ex.Message); }
        finally { QuickConnectPanel.Visibility = Visibility.Collapsed; }
    }

    private void CopyQuickConnectCode()
    {
        if (string.IsNullOrEmpty(QuickConnectCode.Text)) return;
        try
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(QuickConnectCode.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            CopyCodeText.Text = "Copied";
        }
        catch (Exception ex) { Log.Warn("Copying Quick Connect code failed: " + ex.Message); }
    }

    /// <summary>Opens the server's web UI on its Quick Connect page (Jellyfin web route <c>/web/#/quickconnect</c>).</summary>
    private void OpenQuickConnectPage()
    {
        if (_serverUri == null) return;
        try
        {
            var url = new Uri(_serverUri, "web/#/quickconnect").ToString();
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warn("Opening Quick Connect page failed: " + ex.Message); }
    }

    private void CopyQuickConnectCode_Click(object sender, RoutedEventArgs e) => CopyQuickConnectCode();

    private void OpenQuickConnectPage_Click(object sender, RoutedEventArgs e) => OpenQuickConnectPage();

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
