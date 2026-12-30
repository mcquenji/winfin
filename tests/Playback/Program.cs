using Winfin.Player.Mpv;

// Exercise real EOF and replacement without a Jellyfin server, display or audio device.
var path = Path.Combine(AppContext.BaseDirectory, "clip.y4m");
using (var clip = File.Create(path))
{
    clip.Write("YUV4MPEG2 W16 H16 F25:1 Ip A1:1 C420jpeg\n"u8);
    for (int i = 0; i < 25; i++)
    {
        clip.Write("FRAME\n"u8);
        clip.Write(new byte[16 * 16 * 3 / 2]);
    }
}

using var mpv = new MpvPlayer();
mpv.SetOption("vo", "null");
mpv.SetOption("config", "no");
mpv.SetOption("idle", "yes");
mpv.SetOption("keep-open", "yes");
mpv.LogMessage += (_, message) => Console.WriteLine(message);
using var loaded = new AutoResetEvent(false);
mpv.FileLoaded += () => loaded.Set();
mpv.Initialize();

for (int i = 0; i < 4; i++)
{
    mpv.LoadFile(path, i % 2 * TimeSpan.TicksPerSecond / 4);
    if (!loaded.WaitOne(5000)) throw new Exception($"File {i} did not load");
    WaitFor(() => !mpv.Paused && !mpv.EofReached && mpv.TimePos > 0, $"File {i} did not start playing");
    WaitFor(() => mpv.EofReached && mpv.Paused, $"File {i} did not pause at EOF");
}
Console.WriteLine("All transitions played automatically.");

static void WaitFor(Func<bool> condition, string failure)
{
    if (!SpinWait.SpinUntil(condition, 5000)) throw new Exception(failure);
}
