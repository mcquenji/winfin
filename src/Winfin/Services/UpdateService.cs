using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using Winfin.Core;

namespace Winfin.Services;

/// <summary>
/// Self-update via the published .appinstaller (GitHub Pages). Windows also checks it on every launch,
/// this adds an in-app "check / install now" path that restarts the app after updating.
/// </summary>
public sealed partial class UpdateService
{
    public const string SiteUrl = "https://winfin.mcquenji.dev";
    public const string AppInstallerUrl = SiteUrl + "/Winfin.appinstaller";

    public bool IsPackaged { get; }
    public Version CurrentVersion { get; }
    public Version? AvailableVersion { get; private set; }

    public UpdateService()
    {
        try
        {
            var v = Package.Current.Id.Version;
            CurrentVersion = new Version(v.Major, v.Minor, v.Build, v.Revision);
            IsPackaged = true;
        }
        catch
        {
            CurrentVersion = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0, 0);
        }
    }

    /// <summary>Returns the newer version if one is published, otherwise null.</summary>
    public async Task<Version?> CheckAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var xml = await http.GetStringAsync(AppInstallerUrl + "?t=" + DateTime.UtcNow.Ticks, ct).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);
        var main = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName is "MainPackage" or "MainBundle");
        if (main?.Attribute("Version")?.Value is not string vs || !Version.TryParse(vs, out var available)) return null;
        AvailableVersion = available;
        return available > CurrentVersion ? available : null;
    }

    /// <summary>Installs the latest version. The app is shut down by Windows and restarted afterwards.</summary>
    public async Task InstallAsync()
    {
        if (!IsPackaged) throw new InvalidOperationException("Updates can only be installed for the MSIX-installed app.");
        RegisterApplicationRestart(null, 0);
        App.Settings.SaveNow();
        try
        {
            var pm = new PackageManager();
            var result = await pm.AddPackageByAppInstallerFileAsync(new Uri(AppInstallerUrl),
                AddPackageByAppInstallerOptions.ForceTargetAppShutdown, pm.GetDefaultPackageVolume());
            if (result.ExtendedErrorCode != null) throw result.ExtendedErrorCode;
        }
        catch (Exception e)
        {
            Log.Warn("In-app update failed, falling back to App Installer UI: " + e.Message);
            await OpenAppInstallerAsync();
        }
    }

    /// <summary>Hands the .appinstaller to Windows' App Installer UI.</summary>
    public static async Task OpenAppInstallerAsync()
    {
        using var http = new HttpClient();
        var path = Path.Combine(Path.GetTempPath(), "Winfin.appinstaller");
        await File.WriteAllBytesAsync(path, await http.GetByteArrayAsync(AppInstallerUrl));
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string? commandLine, int flags);
}
