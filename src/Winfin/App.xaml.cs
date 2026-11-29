using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Winfin.Player.Mpv;

namespace Winfin;

public partial class App : Application
{
    private Window? _window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var panel = new SwapChainPanel();
        _window = new Window { Title = "Winfin", Content = panel };
        _window.Activate();
        panel.Loaded += (_, _) =>
        {
            var mpv = new MpvPlayer();
            mpv.SetOption("vo", "libmpv");
            mpv.SetOption("hwdec", "auto-safe");
            mpv.SetOption("terminal", "no");
            mpv.Initialize();
            var r = new MpvD3D11Renderer(mpv);
            r.Attach(panel);
            var file = System.Environment.GetEnvironmentVariable("WINFIN_TEST_FILE") ?? "av://lavfi:testsrc2=size=1920x1080:rate=24";
            mpv.Command("loadfile", file);
            var t = new DispatcherTimer { Interval = System.TimeSpan.FromSeconds(1) };
            t.Tick += (_, _) => { _window.Title = $"t={mpv.TimePos:F1} hw={mpv.HwdecCurrent} gpu={r.AdapterName}"; System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "winfin-test.txt"), _window.Title); };
            t.Start();
        };
    }
}
