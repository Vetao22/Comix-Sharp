using System.Text.Json;

namespace ComixRecomp.Core.SaveStates;

public sealed class SaveStateInfo
{
    public int Slot { get; init; }
    public DateTime Timestamp { get; init; }
    public string StatePath { get; init; } = "";
    public string ScreenshotPath { get; init; } = "";
    public string Label { get; init; } = "";
    public long FrameCount { get; init; }
    public bool Exists => File.Exists(StatePath);
}

/// <summary>Slot bookkeeping for save states. Each slot = state blob (.state) + screenshot (.png) + metadata (.json).</summary>
public static class SaveStateManager
{
    public const int SlotCount = 10;
    public const int FormatVersion = 1;

    public static string StatePath(int slot) => Path.Combine(AppPaths.SaveStateDir, $"slot{slot}.state");
    public static string ShotPath(int slot) => Path.Combine(AppPaths.SaveStateDir, $"slot{slot}.png");
    public static string MetaPath(int slot) => Path.Combine(AppPaths.SaveStateDir, $"slot{slot}.json");

    public static IReadOnlyList<SaveStateInfo> List()
    {
        var list = new List<SaveStateInfo>();
        for (int s = 0; s < SlotCount; s++)
        {
            var meta = ReadMeta(s);
            list.Add(meta ?? new SaveStateInfo { Slot = s, StatePath = StatePath(s), ScreenshotPath = ShotPath(s) });
        }
        return list;
    }

    public static SaveStateInfo? ReadMeta(int slot)
    {
        try
        {
            if (!File.Exists(MetaPath(slot)) || !File.Exists(StatePath(slot))) return null;
            var m = JsonSerializer.Deserialize<Meta>(File.ReadAllText(MetaPath(slot)));
            if (m is null) return null;
            return new SaveStateInfo
            {
                Slot = slot, Timestamp = m.Timestamp, Label = m.Label ?? "", FrameCount = m.Frame,
                StatePath = StatePath(slot), ScreenshotPath = ShotPath(slot),
            };
        }
        catch { return null; }
    }

    public static void WriteMeta(int slot, string label, long frame)
    {
        AppPaths.EnsureAll();
        File.WriteAllText(MetaPath(slot), JsonSerializer.Serialize(new Meta { Timestamp = DateTime.Now, Label = label, Frame = frame }));
    }

    public static void Delete(int slot)
    {
        foreach (var p in new[] { StatePath(slot), ShotPath(slot), MetaPath(slot) })
            if (File.Exists(p)) File.Delete(p);
    }

    private sealed class Meta
    {
        public DateTime Timestamp { get; set; }
        public string? Label { get; set; }
        public long Frame { get; set; }
    }
}
