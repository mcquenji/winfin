using System.Diagnostics;
using Microsoft.UI.Xaml;
using Winfin.Core;
using Winfin.Jellyfin;
using Winfin.Services;
using Winfin.Subtitles;

namespace Winfin;

public partial class App : Application
{
    public static string Version { get; } = GetVersion();
    public static SettingsService Settings { get; private set; } = null!;
    public static JellyfinClient Client { get; private set; } = null!;
    public static SubtitleService Subtitles { get; private set; } = null!;
    public static UpdateService Updates { get; private set; } = null!;
    public static MainWindow Window { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Debug.WriteLine("Unhandled: " + e.Exception);
            Log.Error("Unhandled UI exception", e.Exception);
            e.Handled = true;
        };
        if (Environment.GetEnvironmentVariable("WINFIN_TRACE") == "1")
            AppDomain.CurrentDomain.FirstChanceException += (_, e) => Log.Warn("first-chance: " + e.Exception.GetType().Name + ": " + e.Exception.Message + "\n" + Environment.StackTrace);
        TaskScheduler.UnobservedTaskException +=(_, e) => { Log.Error("Unobserved task exception", e.Exception); e.SetObserved(); };
    }

    private static string GetVersion()
    {
        try
        {
            var v = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
        catch
        {
            var v = typeof(App).Assembly.GetName().Version;
            return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// <summary>WINFIN_DEV_BACKGROUND=1: test run that must not steal focus, go fullscreen or register media controls.</summary>
    public static bool DevBackground { get; } = Environment.GetEnvironmentVariable("WINFIN_DEV_BACKGROUND") == "1";

    /// <summary>
    /// Developer hook for screenshot tooling: when WINFIN_DEV_READY_FILE is set, pages write it once their content
    /// (or their error/empty state) is on screen, so captures never show a half-loaded page.
    /// </summary>
    public static void DevReady(string what)
    {
        if (Environment.GetEnvironmentVariable("WINFIN_DEV_READY_FILE") is not { Length: > 0 } path) return;
        try { File.AppendAllText(path, what + Environment.NewLine); } catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Settings = new SettingsService();
        Client = new JellyfinClient(Settings.Current.DeviceId, Environment.MachineName, Version);
        Subtitles = new SubtitleService(Client, Settings);
        Updates = new UpdateService();
        Settings.SaveNow();
        AccentContrast.Apply(Resources);

        Window = new MainWindow();
        if (DevBackground)
        {
            // Automated test runs: show the window behind everything without activating it, so it never takes
            // focus (or the media keys) from whatever the user is doing.
            Window.AppWindow.Show(activateWindow: false);
            Window.SendToBack();
        }
        else Window.Activate();
        _ = Window.StartAsync();
    }
}
