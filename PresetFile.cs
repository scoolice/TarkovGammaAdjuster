using System.Text.Json;

namespace TarkovGammaAdjuster;

/// <summary>Presets in a file of their own, to move to another PC or share.</summary>
internal static class PresetFile
{
    private const int MaxNameLength = 40;

    public static string ToText(IEnumerable<Preset> presets) =>
        JsonSerializer.Serialize(new { Presets = presets }, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Reads an exported file. A whole config.json works too, since both have a Presets list.</summary>
    public static List<Preset> Parse(string text)
    {
        using var file = JsonDocument.Parse(text);
        if (file.RootElement.ValueKind != JsonValueKind.Object ||
            !file.RootElement.TryGetProperty("Presets", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new JsonException("There are no presets in this file.");
        return list.Deserialize<List<Preset>>()!.Where(p => p != null).ToList();
    }

    /// <summary>
    /// Picks what can be added to the existing presets. The file may come from
    /// someone else, so anything the editor itself wouldn't allow is skipped.
    /// </summary>
    public static (List<Preset> Added, List<string> Skipped) PickNew(IEnumerable<Preset> existing, IEnumerable<Preset> imported)
    {
        var all = existing.ToList();
        var added = new List<Preset>();
        var skipped = new List<string>();
        foreach (var preset in imported)
        {
            string name = (preset.Name ?? "").Trim();
            if (name.Length > MaxNameLength) name = name[..MaxNameLength].Trim();
            if (name == "") name = "Imported";

            if (!IsAllowed(preset))
            {
                skipped.Add($"'{name}' has values that are too strong");
                continue;
            }
            if (all.Find(p => p.HasSameValues(preset)) is { } twin)
            {
                skipped.Add($"'{name}' is the same as '{twin.Name}'");
                continue;
            }

            var result = preset with { Name = GetFreeName(name, all) };
            all.Add(result);
            added.Add(result);
        }
        return (added, skipped);
    }

    private static bool IsAllowed(Preset p) =>
        p.Gamma is >= 0.5 and <= 2.5 && p.Brightness is >= -0.2 and <= 0.2 && p.Contrast is >= 0.5 and <= 1.5 &&
        (p.Vibrance == null || p.Vibrance is >= 0 and <= 100) &&
        GammaRampBuilder.IsWithinWindowsLimit(GammaRampBuilder.Build(p.Gamma, p.Brightness, p.Contrast));

    private static string GetFreeName(string name, List<Preset> taken)
    {
        string result = name;
        for (int n = 2; taken.Any(p => string.Equals(p.Name, result, StringComparison.OrdinalIgnoreCase)); n++)
        {
            string ending = $" ({n})";
            result = name[..Math.Min(name.Length, MaxNameLength - ending.Length)] + ending;
        }
        return result;
    }
}
