using System.Text.Json;

namespace SI5351Toolkit;

/// <summary>What the program remembers between runs (%APPDATA%\SI5351Toolkit\settings.json).</summary>
public sealed class AppSettings
{
    public string Port { get; set; } = "";
    public ChipVariant Variant { get; set; } = ChipVariant.A;
    public int Outputs { get; set; } = 3;
    public int StepIndex { get; set; } = 3;
    public bool PollStatus { get; set; }
    public bool AutoSave { get; set; } = true;
    public int Width { get; set; }
    public int Height { get; set; }
    public string LastProfileFolder { get; set; } = "";

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SI5351Toolkit");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
