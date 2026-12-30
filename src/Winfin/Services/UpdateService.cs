using Velopack;
using Velopack.Sources;

namespace Winfin.Services;

/// <summary>Stages stable GitHub releases for the next launch, or an immediate restart from the UI.</summary>
public sealed class UpdateService
{
    private readonly UpdateManager _manager = new(new GithubSource(
        "https://github.com/mcquenji/winfin", accessToken: null, prerelease: false));
    private Task<string?>? _check;
    private VelopackAsset? _ready;

    public bool IsInstalled => _manager.IsInstalled;

    // Settings and the startup check can overlap. Share the download and retry failed checks.
    public Task<string?> CheckAsync()
    {
        if (_check is { IsCompleted: false }) return _check;
        return _check = CheckAndDownloadAsync();
    }

    private async Task<string?> CheckAndDownloadAsync()
    {
        if (!IsInstalled) return null;
        if (_ready == null)
        {
            if (await _manager.CheckForUpdatesAsync() is not { } update) return null;
            await _manager.DownloadUpdatesAsync(update);
            _ready = update.TargetFullRelease;
        }
        return _ready.Version.ToString();
    }

    public void Restart()
    {
        if (_ready == null) return;
        _manager.WaitExitThenApplyUpdates(_ready, silent: true, restart: true);
        App.Window.Close(); // Runs the normal settings save and playback shutdown handlers.
    }
}
