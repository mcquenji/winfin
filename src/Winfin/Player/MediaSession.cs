using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Winfin.Core;

namespace Winfin.Player;

/// <summary>
/// Connects playback to Windows' media controls (media keys, the volume/Quick Settings media flyout, lock screen).
/// mpv plays the video; a muted, empty MediaPlayer only provides the SystemMediaTransportControls instance,
/// which is the supported way for desktop apps to get one.
/// </summary>
public sealed class MediaSession : IDisposable
{
    private readonly MediaPlayer _player = new();
    private readonly SystemMediaTransportControls _smtc;
    private DateTime _lastTimeline = DateTime.MinValue;

    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? StopRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action<double>? SeekRelativeRequested;
    public event Action<TimeSpan>? SeekToRequested;

    public MediaSession()
    {
        _player.CommandManager.IsEnabled = false; // we drive the controls ourselves
        _smtc = _player.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsStopEnabled = true;
        _smtc.IsFastForwardEnabled = true;
        _smtc.IsRewindEnabled = true;
        _smtc.ButtonPressed += OnButtonPressed;
        _smtc.PlaybackPositionChangeRequested += (_, e) => SeekToRequested?.Invoke(e.RequestedPlaybackPosition);
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        switch (e.Button)
        {
            case SystemMediaTransportControlsButton.Play: PlayRequested?.Invoke(); break;
            case SystemMediaTransportControlsButton.Pause: PauseRequested?.Invoke(); break;
            case SystemMediaTransportControlsButton.Stop: StopRequested?.Invoke(); break;
            case SystemMediaTransportControlsButton.Next: NextRequested?.Invoke(); break;
            case SystemMediaTransportControlsButton.Previous: PreviousRequested?.Invoke(); break;
            case SystemMediaTransportControlsButton.FastForward: SeekRelativeRequested?.Invoke(30); break;
            case SystemMediaTransportControlsButton.Rewind: SeekRelativeRequested?.Invoke(-10); break;
        }
    }

    public void SetMetadata(string title, string? subtitle, string? imageUrl)
    {
        try
        {
            var u = _smtc.DisplayUpdater;
            u.ClearAll();
            u.Type = MediaPlaybackType.Video;
            u.VideoProperties.Title = title;
            u.VideoProperties.Subtitle = subtitle ?? "";
            u.AppMediaId = "Winfin";
            if (imageUrl != null) u.Thumbnail = RandomAccessStreamReference.CreateFromUri(new Uri(imageUrl));
            u.Update();
        }
        catch (Exception e) { Log.Warn("Media controls metadata failed: " + e.Message); }
    }

    public void SetNavigation(bool hasPrevious, bool hasNext)
    {
        _smtc.IsPreviousEnabled = hasPrevious;
        _smtc.IsNextEnabled = hasNext;
    }

    public void SetState(bool playing, bool buffering = false)
        => _smtc.PlaybackStatus = buffering ? MediaPlaybackStatus.Changing : playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;

    /// <summary>Updates the timeline (throttled; Windows only needs occasional updates).</summary>
    public void SetTimeline(double positionSeconds, double durationSeconds, bool force = false)
    {
        if (durationSeconds <= 0) return;
        if (!force && DateTime.UtcNow - _lastTimeline < TimeSpan.FromSeconds(5)) return;
        _lastTimeline = DateTime.UtcNow;
        try
        {
            _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = TimeSpan.FromSeconds(Math.Clamp(positionSeconds, 0, durationSeconds)),
                MaxSeekTime = TimeSpan.FromSeconds(durationSeconds),
                EndTime = TimeSpan.FromSeconds(durationSeconds),
            });
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            _smtc.ButtonPressed -= OnButtonPressed;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _smtc.IsEnabled = false;
        }
        catch { }
        _player.Dispose();
    }
}
