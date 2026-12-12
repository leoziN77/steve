using System.IO;
using System.Text.Json;

namespace Steve;

internal sealed record ProjectActivity(string Project, int Turns);
internal sealed record WeekActivity(DateTime Start, ProjectActivity[] Projects, int Sessions)
{
    public int Turns => Projects.Sum(project => project.Turns);
}

internal static class WeeklyActivity
{
    private static readonly string SteveLog = Path.Combine(Preferences.Folder, "codex-activity.jsonl");
    private static readonly JsonSerializerOptions Serializer = new(JsonSerializerDefaults.Web);
    private sealed record Entry(DateTimeOffset When, string Project, string Session);

    public static void Record(string directory, string session)
    {
        Directory.CreateDirectory(Preferences.Folder);
        File.AppendAllText(SteveLog, JsonSerializer.Serialize(new Entry(DateTimeOffset.Now, ProjectName(directory), session), Serializer) + Environment.NewLine);
    }

    public static WeekActivity[] Read(CancellationToken cancel)
    {
        var current = WeekOf(DateTime.Now);
        var first = current.AddDays(-77);
        var weeks = Enumerable.Range(0, 12).ToDictionary(index => first.AddDays(index * 7), _ => new List<Entry>());

        void Add(Entry entry)
        {
            if (weeks.TryGetValue(WeekOf(entry.When.LocalDateTime), out var week))
                week.Add(entry);
        }

        if (File.Exists(SteveLog))
            ReadLines(SteveLog, cancel, line => { if (JsonSerializer.Deserialize<Entry>(line, Serializer) is { } entry) Add(entry); });

        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(codexHome))
            codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

        foreach (var root in new[] { "sessions", "archived_sessions" }.Select(folder => Path.Combine(codexHome, folder)))
        {
            if (!Directory.Exists(root))
                continue;
            var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(root, "rollout-*.jsonl", enumeration))
            {
                cancel.ThrowIfCancellationRequested();
                if (File.GetLastWriteTime(file) < first)
                    continue;
                var project = "Sem pasta";
                var session = Path.GetFileNameWithoutExtension(file);
                var skip = false;
                var turns = new HashSet<string>(StringComparer.Ordinal);
                ReadLines(file, cancel, line =>
                {
                    if (skip || (!line.Contains("\"session_meta\"", StringComparison.Ordinal) && !line.Contains("\"task_started\"", StringComparison.Ordinal)
                        && !line.Contains("\"turn_started\"", StringComparison.Ordinal)))
                        return;
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    if (!root.TryGetProperty("payload", out var payload))
                        return;
                    var kind = CodexSession.ReadText(root, "type");
                    if (kind == "session_meta")
                    {
                        var source = payload.TryGetProperty("source", out var value) ? value : default;
                        skip = CodexSession.ReadText(payload, "thread_source") == "subagent"
                            || source.ValueKind == JsonValueKind.Object && source.TryGetProperty("subagent", out _);
                        project = ProjectName(CodexSession.ReadText(payload, "cwd"));
                        session = CodexSession.ReadText(payload, "id") ?? session;
                    }
                    else if (kind == "event_msg" && CodexSession.ReadText(payload, "type") is "task_started" or "turn_started"
                        && DateTimeOffset.TryParse(CodexSession.ReadText(root, "timestamp"), out var when))
                    {
                        var turn = CodexSession.ReadText(payload, "turn_id");
                        if (turn is null || turns.Add(turn))
                            Add(new Entry(when, project, session));
                    }
                });
            }
        }

        return weeks.Select(week => new WeekActivity(week.Key,
            week.Value.GroupBy(entry => entry.Project, StringComparer.OrdinalIgnoreCase)
                .Select(project => new ProjectActivity(project.Key, project.Count()))
                .OrderByDescending(project => project.Turns).ThenBy(project => project.Project).ToArray(),
            week.Value.Select(entry => entry.Session).Distinct().Count())).ToArray();
    }

    private static void ReadLines(string file, CancellationToken cancel, Action<string> parse)
    {
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
            using var reader = new StreamReader(input);
            while (reader.ReadLine() is { } line)
            {
                cancel.ThrowIfCancellationRequested();
                try { parse(line); }
                catch (JsonException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string ProjectName(string? directory)
    {
        var name = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        return string.IsNullOrWhiteSpace(name) ? "Sem pasta" : name;
    }

    private static DateTime WeekOf(DateTime day) => day.Date.AddDays(-((int)day.DayOfWeek + 6) % 7);
}
