using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Winfin.Core;
using Winfin.Views;

namespace Winfin;

public sealed partial class MainWindow : Window
{
    public ShellPage? Shell => RootFrame.Content as ShellPage;
    public bool IsFullscreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
    public ElementTheme CurrentTheme => Root.ActualTheme;
    public event Action? FullscreenChanged;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SystemBackdrop = new MicaBackdrop();
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")); } catch { }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 920));
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_SIZE")?.Split('x') is [var dw, var dh] && int.TryParse(dw, out var w) && int.TryParse(dh, out var h))
            AppWindow.Resize(new Windows.Graphics.SizeInt32(w, h));
        ApplyTheme();
        App.Settings.Changed += ApplyTheme;
        Root.ActualThemeChanged += (_, _) => UpdateCaptionColors();
        Closed += (_, _) => App.Settings.SaveNow();

        // Ctrl+F / Ctrl+E jump to search from anywhere in the library (not in the player, which has its own keys).
        foreach (var key in new[] { Windows.System.VirtualKey.F, Windows.System.VirtualKey.E })
        {
            var accel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            accel.Invoked += (_, a) => { if (RootFrame.Content is ShellPage) { FocusSearch(selectAll: true); a.Handled = true; } };
            Root.KeyboardAccelerators.Add(accel);
        }
        // Back: Alt+Left and the keyboard's Back key, like other Windows apps (the player handles its own keys).
        foreach (var (key, mods) in new[] { (Windows.System.VirtualKey.Left, Windows.System.VirtualKeyModifiers.Menu), (Windows.System.VirtualKey.GoBack, Windows.System.VirtualKeyModifiers.None) })
        {
            var accel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = mods };
            accel.Invoked += (_, a) => { if (RootFrame.Content is ShellPage) a.Handled = GoBack(); };
            Root.KeyboardAccelerators.Add(accel);
        }
        Root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        // The mouse's back button.
        Root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (RootFrame.Content is ShellPage && e.GetCurrentPoint(Root).Properties.IsXButton1Pressed) e.Handled = GoBack();
        }), true);

        // The title bar control itself should never hold keyboard focus (its buttons still can): when the focused
        // control disappears, focus would land on it, out of reach of the page's shortcuts.
        AppTitleBar.IsTabStop = false;
        Popups.KeepSuggestionsInWindow(SearchBox);
        _suggestions = new SearchSuggestions(SearchBox);
        // Wide enough for titles in the dropdown (it is as wide as the field) where the window has the room.
        Root.SizeChanged += (_, e) => SearchBox.Width = Math.Clamp(e.NewSize.Width * 0.36, 320, 560);
    }

    /// <summary>Bumped when the server has the latest position / watched state after playback (see PlaybackReported).</summary>
    public int PlaybackVersion { get; private set; }

    /// <summary>Raised on the UI thread after a stopped-playback report reached the server, so pages refresh progress.</summary>
    public event Action? PlaybackReported;

    public void NotifyPlaybackReported()
    {
        PlaybackVersion++;
        PlaybackReported?.Invoke();
    }

    /// <summary>Puts the window at the bottom of the z-order without activating it (background test runs).</summary>
    public void SendToBack()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SetWindowPos(hwnd, 1 /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* NOSIZE | NOMOVE | NOACTIVATE */);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    public void ApplyTheme()
    {
        Root.RequestedTheme = App.Settings.Current.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        UpdateCaptionColors();
    }

    /// <summary>
    /// Caption buttons (minimize/maximize/close) are drawn by the system, which follows the Windows theme, not the
    /// app's: color them for the effective app theme (and white over the always-dark player).
    /// </summary>
    public void UpdateCaptionColors()
    {
        bool dark = RootFrame.Content is PlayerPage || Root.ActualTheme == ElementTheme.Dark;
        var tb = AppWindow.TitleBar;
        Windows.UI.Color A(byte a, byte v) => Windows.UI.Color.FromArgb(a, v, v, v);
        byte fg = dark ? (byte)255 : (byte)0;
        tb.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        tb.ButtonForegroundColor = A(255, fg);
        tb.ButtonHoverForegroundColor = A(255, fg);
        tb.ButtonPressedForegroundColor = A(255, fg);
        tb.ButtonInactiveForegroundColor = A(0x72, fg);
        tb.ButtonHoverBackgroundColor = A(dark ? (byte)0x15 : (byte)0x0F, fg);
        tb.ButtonPressedBackgroundColor = A(dark ? (byte)0x0B : (byte)0x09, fg);
        SetDarkFrame(dark);
    }

    private bool? _darkFrame;

    /// <summary>
    /// The window's dark-mode flag, not the XAML theme, decides the frame's 1 px top edge and Mica's light/dark tint,
    /// and it otherwise follows the Windows theme. Keep it in step with the app's theme, and dark while the
    /// always-dark player shows. (Full screen has no frame edge at all, see <see cref="SetFullscreen"/>.)
    /// </summary>
    private void SetDarkFrame(bool dark)
    {
        if (_darkFrame == dark) return;
        _darkFrame = dark;
        int on = dark ? 1 : 0;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    public async Task StartAsync()
    {
        var s = App.Settings.Current;
        if (s.ServerUrl != null && s.ServerId != null && s.UserId != null && Secrets.Get(Secrets.JellyfinToken(s.ServerId, s.UserId)) is string token)
        {
            App.Client.Configure(new Uri(s.ServerUrl), token, s.UserId);
            RootFrame.Navigate(typeof(ShellPage));
            try
            {
                await App.Client.GetCurrentUserAsync();
                _ = App.Client.ReportCapabilitiesAsync();
                // Developer hooks for automated testing.
                switch (Environment.GetEnvironmentVariable("WINFIN_DEV_PAGE"))
                {
                    case "settings": Navigate(typeof(SettingsPage)); break;
                    case { Length: > 0 } p when p.StartsWith("search:"): Navigate(typeof(SearchPage), p[7..]); break;
                    case { Length: > 0 } p when p.StartsWith("type:"):
                        // Like typing in the search field (the text arrives as user input).
                        await Task.Delay(1500);
                        FocusSearch();
                        if (Shelf.FindChild<TextBox>(SearchBox) is TextBox field) field.SelectedText = p[5..];
                        break;
                    case { Length: > 0 } p when p.StartsWith("library:"):
                        var lib = Shell != null ? await Shell.FindLibraryAsync(p[8..]) : null;
                        Navigate(typeof(LibraryPage), lib != null ? LibraryArgs.ForLibrary(lib) : new LibraryArgs { ParentId = p[8..], Title = "Library", CollectionType = "tvshows" });
                        break;
                }
                if (Environment.GetEnvironmentVariable("WINFIN_DEV_OPEN") is { Length: > 0 } openId) Navigate(typeof(ItemPage), new ItemArgs(await DevItemIdAsync(openId)));
                if (Environment.GetEnvironmentVariable("WINFIN_DEV_PLAY") is { Length: > 0 } playId)
                {
                    var play = await App.Client.GetItemAsync(await DevItemIdAsync(playId));
                    OpenPlayer(new PlayRequest
                    {
                        Item = await Navigator.PlayableForAsync(play) ?? play,
                        CollectionId = play.IsCollection ? play.Id : null,
                        StartTicks = double.TryParse(Environment.GetEnvironmentVariable("WINFIN_DEV_START"), System.Globalization.CultureInfo.InvariantCulture, out var startSec) ? (long)(startSec * 10_000_000) : null,
                    });
                }
            }
            catch (Jellyfin.JellyfinException e) when (e.Status == System.Net.HttpStatusCode.Unauthorized)
            {
                App.Client.SignOutLocal();
                SignedOut();
                ShowMessage("Signed out", "Your session expired. Please sign in again.", InfoBarSeverity.Warning);
            }
            catch (Exception e)
            {
                Log.Warn("Could not refresh user: " + e.Message);
                ShowMessage("Server unreachable", e.Message, InfoBarSeverity.Warning);
            }
        }
        else if (Environment.GetEnvironmentVariable("WINFIN_DEV_PAGE") == "settings")
        {
            RootFrame.Navigate(typeof(ShellPage));
            Navigate(typeof(SettingsPage));
        }
        else
        {
            RootFrame.Navigate(typeof(LoginPage));
        }
        _ = CheckForUpdatesAsync();
    }

    /// <summary>Developer hooks take an item id or "Type:name" (e.g. "BoxSet:Godzilla Collection").</summary>
    private static async Task<string> DevItemIdAsync(string id)
        => id.Split(':', 2) is [var type, var name]
            ? (await App.Client.GetItemsAsync(new Jellyfin.JellyfinClient.ItemQuery { SearchTerm = name, IncludeItemTypes = type, Limit = 1 })).Items.FirstOrDefault()?.Id ?? id
            : id;

    private async Task CheckForUpdatesAsync()
    {
        if (!App.Settings.Current.CheckForUpdates || !App.Updates.IsInstalled) return;
        try
        {
            if (await App.Updates.CheckAsync() is string v)
            {
                var install = new Button { Content = "Update and restart" };
                install.Click += (_, _) =>
                {
                    try { App.Updates.Restart(); }
                    catch (Exception e) { ShowMessage("Update failed", e.Message, InfoBarSeverity.Error); }
                };
                ShowMessage("Update available", $"Winfin {v} will install the next time you open the app.", InfoBarSeverity.Informational, install, autoClose: false);
            }
        }
        catch (Exception e) { Log.Warn("Update check failed: " + e.Message); }
    }

    // ------------------------------------------------------------------ navigation

    public void SignedIn()
    {
        RootFrame.Navigate(typeof(ShellPage));
        RootFrame.BackStack.Clear();
    }

    public void SignedOut()
    {
        // The shell is cached (with its libraries, home page and history): drop it, so the next sign-in, maybe as
        // someone else or on another server, starts from a fresh shell instead of the previous account's content.
        if (Shell is ShellPage shell) shell.NavigationCacheMode = NavigationCacheMode.Disabled;
        RootFrame.Navigate(typeof(LoginPage));
        RootFrame.BackStack.Clear();
    }

    /// <summary>Navigates the content area (inside the shell).</summary>
    public void Navigate(Type page, object? parameter = null)
    {
        if (RootFrame.Content is PlayerPage) RootFrame.GoBack();
        Shell?.ContentFrame.Navigate(page, parameter, new Microsoft.UI.Xaml.Media.Animation.DrillInNavigationTransitionInfo());
    }

    /// <param name="section">Settings section to open at (e.g. "Downloads").</param>
    public void OpenSettings(string? section = null)
    {
        if (RootFrame.Content is PlayerPage) ClosePlayer();
        Shell?.ContentFrame.Navigate(typeof(SettingsPage), section, new Microsoft.UI.Xaml.Media.Animation.EntranceNavigationTransitionInfo());
    }

    public void OpenPlayer(PlayRequest request)
    {
        RootFrame.Navigate(typeof(PlayerPage), request, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
    }

    public void ClosePlayer()
    {
        SetFullscreen(false);
        if (RootFrame.Content is PlayerPage && RootFrame.CanGoBack) RootFrame.GoBack();
    }

    private void AppTitleBar_BackRequested(TitleBar sender, object args) => GoBack();

    public bool GoBack()
    {
        if (RootFrame.Content is PlayerPage)
        {
            ClosePlayer();
            return true;
        }
        if (Shell?.ContentFrame.CanGoBack == true)
        {
            Shell.ContentFrame.GoBack();
            return true;
        }
        return false;
    }

    private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args) => Shell?.TogglePane();

    private void RootFrame_Navigated(object sender, NavigationEventArgs e) => UpdateChrome();

    public void UpdateChrome()
    {
        bool inShell = RootFrame.Content is ShellPage;
        bool inPlayer = RootFrame.Content is PlayerPage;
        SearchBox.Visibility = inShell ? Visibility.Visible : Visibility.Collapsed;
        AppTitleBar.IsPaneToggleButtonVisible = inShell;
        // The player overlay has its own back button and title; the sign-in page has nowhere to go back to.
        AppTitleBar.IsBackButtonVisible = inShell;
        AppTitleBar.IsBackButtonEnabled = Shell?.ContentFrame.CanGoBack ?? false;
        AppTitleBar.Visibility = inPlayer && IsFullscreen ? Visibility.Collapsed : Visibility.Visible;
        AppTitleBar.Title = inPlayer ? "" : "Winfin";
        if (!inPlayer) Title = "Winfin";
        AppTitleBar.RequestedTheme = inPlayer ? ElementTheme.Dark : ElementTheme.Default;
        AppTitleBar.Background = inPlayer ? new SolidColorBrush(Microsoft.UI.Colors.Black) : null;
        UpdateCaptionColors();
    }

    private readonly SearchSuggestions _suggestions;

    /// <summary>Starts a title from the search dropdown right away, without opening its page.</summary>
    public void PlaySuggestion(Jellyfin.BaseItemDto item)
    {
        _suggestions.Close();
        _ = Navigator.PlayAnyAsync(item);
    }

    public void FocusSearch(bool selectAll = false)
    {
        if (SearchBox.Visibility != Visibility.Visible) return;
        SearchBox.Focus(FocusState.Keyboard);
        if (selectAll && Shelf.FindChild<TextBox>(SearchBox) is TextBox box) box.SelectAll();
    }

    /// <summary>Keeps the search field showing the query of the results on screen, so it can be refined in place.</summary>
    public void SetSearchText(string text)
    {
        if (SearchBox.Text != text) SearchBox.Text = text;
    }

    // ------------------------------------------------------------------ fullscreen

    public void SetFullscreen(bool fullscreen)
    {
        if (fullscreen == IsFullscreen) return;
        // With content extended into the title bar, Windows keeps a 1 px frame edge at the top of the window, even in
        // full screen (white in light mode, right above the video). Full screen has no title bar: drop the extension
        // there, and bring it back with the windowed title bar.
        if (fullscreen) ExtendsContentIntoTitleBar = false;
        AppWindow.SetPresenter(fullscreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
        if (!fullscreen)
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        }
        UpdateChrome();
        FullscreenChanged?.Invoke();
    }

    /// <summary>Sets the window title (taskbar, Alt+Tab). The player shows its own title in the overlay.</summary>
    public void SetTitleText(string text) => Title = text;

    // ------------------------------------------------------------------ notifications

    private CancellationTokenSource? _infoCts;

    public void ShowMessage(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational, ButtonBase? action = null, bool autoClose = true)
    {
        DispatcherQueue.TryEnqueue(async () =>
        {
            _infoCts?.Cancel();
            GlobalInfoBar.Title = title;
            GlobalInfoBar.Message = message;
            GlobalInfoBar.Severity = severity;
            GlobalInfoBar.ActionButton = action;
            GlobalInfoBar.IsOpen = true;
            if (!autoClose) return;
            var cts = _infoCts = new CancellationTokenSource();
            try { await Task.Delay(TimeSpan.FromSeconds(severity == InfoBarSeverity.Error ? 10 : 6), cts.Token); GlobalInfoBar.IsOpen = false; }
            catch (TaskCanceledException) { }
        });
    }
}
