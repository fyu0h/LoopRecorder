using System;
using System.IO;
using System.Text.Json;

namespace LoopRecorder;

internal sealed record Preferences
{
    private static string SettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LoopRecorder", "settings.json");

    private static string DefaultDirectory
    {
        get
        {
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (videos.Length == 0)
                videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
            return Path.Combine(videos, "循环录屏");
        }
    }

    public string Directory { get; init; } = DefaultDirectory;
    public string Display { get; init; } = "";
    public int Height { get; init; }
    public int Fps { get; init; } = 30;
    public int Minutes { get; init; } = 5;
    public int Capacity { get; init; } = 20;
    public int Reserve { get; init; } = 2;
    public bool Cursor { get; init; } = true;
    public bool Audio { get; init; }

    public static Preferences Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(SettingsFile));
            if (saved != null && !string.IsNullOrWhiteSpace(saved.Directory)
                && Path.IsPathFullyQualified(saved.Directory)) return saved;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        var file = SettingsFile;
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(file + ".tmp", file, true);
    }
}
