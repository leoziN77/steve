using System.IO;
using System.Text.Json;

namespace Steve;

public sealed record City(string Name, string Region, string Country, double Latitude, double Longitude, string TimeZone)
{
    public override string ToString() => string.Join(" · ", new[] { Name, Region, Country }.Where(x => !string.IsNullOrEmpty(x)).Distinct());
}

public sealed class Preferences
{
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steve");
    private static readonly string FileName = Path.Combine(Folder, "settings.json");

    public string? Monitor { get; set; }
    public bool Clock { get; set; } = true;
    public bool Date { get; set; }
    public bool Weather { get; set; }
    public bool Spotify { get; set; } = true;
    public bool AlbumColors { get; set; } = true;
    public int AutoCollapseSeconds { get; set; }
    public string AccentTheme { get; set; } = "Roxo";
    public bool Motion { get; set; } = true;
    public bool HideWhenFullscreen { get; set; }
    public AgentProvider Agent { get; set; }
    public bool Dictation { get; set; }
    public DictationKey DictationShortcut { get; set; }
    public string DictationLanguage { get; set; } = "pt";
    public string? DictationMicrophone { get; set; }
    public string? CodexWorkspace { get; set; }
    public int Offset { get; set; } = 12;
    public City? City { get; set; }

    public static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var temporary = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, FileName, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
