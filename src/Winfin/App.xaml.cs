using Microsoft.UI.Xaml;

namespace Winfin;

public partial class App : Application
{
    private Window? _window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new Window { Title = "Winfin" };
        _window.Activate();
    }
}
