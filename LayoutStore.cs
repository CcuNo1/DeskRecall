using System.IO;
using System.Text.Json;

namespace DesktopLayoutAssistant;

internal record Slot(string Name, List<DesktopIcon>? Items = null, DateTime? Saved = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsResave => Items?.Any(i => string.IsNullOrWhiteSpace(i.ParsingName)) == true;
    public bool IsPlaceholder { get; init; } = Name == "空白布局" && Items == null;
}
internal sealed class LayoutGroup
{
    public List<Slot> Slots { get; set; } = [new("日常办公"), new("编程开发"), new("空白布局")];
    public List<Slot> History { get; set; } = [];
    public int Selected { get; set; }

    public string NextName()
    {
        var names = Slots.Select(slot => slot.Name).ToHashSet();
        int number = Slots.Count + 1;
        while (names.Contains($"布局 {number}")) number++;
        return $"布局 {number}";
    }
}

internal sealed class LayoutStore(string directory)
{
    public string DirectoryPath => directory;
    private readonly string file = Path.Combine(directory, "wpf-layouts.json");
    private readonly string original = Path.Combine(directory, "layouts.json");

    private sealed class Data
    {
        public bool Ask { get; set; } = true;
        public bool CloseToTray { get; set; }
        public bool Pulse { get; set; }
        public Dictionary<string, LayoutGroup> Groups { get; set; } = [];
    }
    private Data data = Read<Data>(Path.Combine(directory, "wpf-layouts.json"));
    public bool Ask => data.Ask;
    public bool CloseToTray => data.CloseToTray;
    public bool Pulse => data.Pulse;
    public IEnumerable<DisplayProfile> Profiles => data.Groups.Keys
        .Select(key => JsonSerializer.Deserialize<DisplayProfile>(key))
        .OfType<DisplayProfile>().Where(p => p.Screens is { Length: > 0 } && p.Screens.Any(s => s.Primary));
    public LayoutGroup Get(string key) => data.Groups.GetValueOrDefault(key) ?? new();

    private static T Read<T>(string path) where T : new() =>
        !File.Exists(path) ? new T() : JsonSerializer.Deserialize<T>(File.ReadAllText(path))
            ?? throw new InvalidDataException("布局文件无法读取，已保留原文件。");

    public void Save(string key, LayoutGroup group, bool ask) =>
        Write(new Data { Ask = ask, Pulse = data.Pulse, CloseToTray = data.CloseToTray, Groups = new(data.Groups) { [key] = group } });

    public void Preferences(bool pulse, bool closeToTray, bool ask) =>
        Write(new Data { Ask = ask, Pulse = pulse, CloseToTray = closeToTray, Groups = data.Groups });

    private void Write(Data next)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(next));
        File.Move(file + ".tmp", file, true);
        data = next;
    }

    // Legacy data is only copied into a new slot, never edited on disk.
    public IEnumerable<Slot> Legacy(DisplayProfile current)
    {
        foreach (var (key, items) in Read<Dictionary<string, List<DesktopIcon>>>(original))
        {
            var label = key == current.OldKey ? "旧版 · 屏幕尺寸匹配" :
                key.StartsWith("ratio:") ? key[6..].Replace(":slot:", " · 存档 ") :
                $"旧版 · {key[..Math.Min(8, key.Length)]}";
            yield return new(label, items);
        }
    }
}
