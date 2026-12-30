using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;
using Winfin.Core;

namespace Winfin;

internal static class Program
{
    [STAThread]
    public static void Main()
    {
        // Install and update hooks must run before WinUI creates a window or opens user data.
        VelopackApp.Build().OnFirstRun(_ => SettingsService.ImportMsixSettings()).Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
            new App();
        });
    }
}
