using System.Text.Json;

namespace TarkovGammaAdjuster;

/// <summary>
/// What we put on which monitor, and the user's normal ramp. Saved just before the
/// write, so after a crash the screen may still show what was there before it
/// (Before), such as the previous step while a slider is being dragged.
/// </summary>
internal sealed record RampMarker(string MonitorId, NativeMethods.RAMP Neutral, NativeMethods.RAMP Applied,
    NativeMethods.RAMP? Before = null)
{
    public bool IsLeftover(NativeMethods.RAMP shown) =>
        GammaRampBuilder.Matches(shown, Applied) || (Before is { } before && GammaRampBuilder.Matches(shown, before));
}

/// <summary>
/// A small file that exists only while the Tarkov ramp may be on screen. If it is
/// still there at startup, the last run ended without restoring the display.
/// </summary>
internal sealed class RampMarkerStore
{
    private sealed class FileFormat
    {
        public string MonitorId { get; set; } = "";
        public ushort[][] Neutral { get; set; } = [];
        public ushort[][] Applied { get; set; } = [];
        public ushort[][] Before { get; set; } = []; // empty = not known, or a file from an older version
    }

    private readonly string _path;

    public RampMarkerStore(string path) => _path = path;

    public RampMarker? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var file = JsonSerializer.Deserialize<FileFormat>(File.ReadAllText(_path));
            if (file == null || !IsValid(file.Neutral) || !IsValid(file.Applied))
            {
                Logger.Log("Ignoring an unreadable ramp marker file.");
                return null;
            }
            Logger.Log("Found a ramp marker: the previous run did not restore the display.");
            return new RampMarker(file.MonitorId, ToRamp(file.Neutral), ToRamp(file.Applied),
                IsValid(file.Before) ? ToRamp(file.Before) : null);
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not read the ramp marker: {ex.Message}");
            return null;
        }
    }

    public void Save(RampMarker marker)
    {
        try
        {
            var json = JsonSerializer.Serialize(new FileFormat
            {
                MonitorId = marker.MonitorId,
                Neutral = [marker.Neutral.Red, marker.Neutral.Green, marker.Neutral.Blue],
                Applied = [marker.Applied.Red, marker.Applied.Green, marker.Applied.Blue],
                Before = marker.Before is { } before ? [before.Red, before.Green, before.Blue] : []
            });
            // Write then rename, so a crash can't leave a half-written file.
            File.WriteAllText(_path + ".tmp", json);
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not save the ramp marker: {ex.Message}");
        }
    }

    public void Clear()
    {
        try
        {
            File.Delete(_path);
        }
        catch (Exception ex)
        {
            Logger.Log($"Could not delete the ramp marker: {ex.Message}");
        }
    }

    private static bool IsValid(ushort[][]? channels) =>
        channels is { Length: 3 } && channels.All(c => c is { Length: 256 });

    private static NativeMethods.RAMP ToRamp(ushort[][] c) => new() { Red = c[0], Green = c[1], Blue = c[2] };
}
