using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Steve;

public enum AgentProvider { Codex, Claude }

internal interface IAgentSession : IDisposable
{
    event Action<JsonElement>? Message;
    event Action? Ended;
    string? ThreadId { get; }
    Task ConnectAsync(string directory);
    Task SendAsync(string text);
    Task RespondAsync(JsonElement id, object result);
    Task UnsupportedAsync(JsonElement id);
}

internal static class AgentCli
{
    public static string Name(AgentProvider provider) => provider == AgentProvider.Claude ? "Claude" : "Codex";
    public static string LoginCommand(AgentProvider provider) => provider == AgentProvider.Claude ? "claude auth status" : "codex login";
    public static IAgentSession Create(AgentProvider provider) => provider == AgentProvider.Claude ? new ClaudeSession() : new CodexSession();

    public static string FindExecutable(AgentProvider provider)
    {
        var filename = provider == AgentProvider.Claude ? "claude.exe" : "codex.exe";
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(folder => folder.Trim('"', ' ')).Where(Path.IsPathFullyQualified).ToArray();
        foreach (var path in paths)
        {
            if (File.Exists(Path.Combine(path, filename)))
                return Path.Combine(path, filename);
        }

        if (provider == AgentProvider.Claude)
        {
            var nativeInstall = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", filename);
            if (File.Exists(nativeInstall))
                return nativeInstall;
        }
        else
        {
            var npmDefault = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
            foreach (var searchRoot in paths.Append(npmDefault).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var npmScope = Path.Combine(searchRoot, "node_modules", "@openai");
                var package = Path.Combine(npmScope, "codex");
                foreach (var platform in new[] { Path.Combine(npmScope, "codex-win32-x64"),
                    Path.Combine(package, "node_modules", "@openai", "codex-win32-x64"), package })
                {
                    var native = Path.Combine(platform, "vendor", "x86_64-pc-windows-msvc", "bin", filename);
                    if (File.Exists(native))
                        return native;
                }
            }
            var app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin");
            if (Directory.Exists(app) && Directory.EnumerateDirectories(app).Select(folder => new FileInfo(Path.Combine(folder, filename)))
                .Where(file => file.Exists).OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault() is { } bundled)
                return bundled.FullName;
        }
        throw new InvalidOperationException($"Instale o {Name(provider)} CLI e execute {LoginCommand(provider)} no terminal.");
    }

    public static ProcessStartInfo StartInfo(AgentProvider provider, string directory, params string[] arguments)
    {
        var info = new ProcessStartInfo(FindExecutable(provider))
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return info;
    }

    public static async Task<bool> IsSignedInAsync(AgentProvider provider, CancellationToken cancellationToken)
    {
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var info = provider == AgentProvider.Claude ? StartInfo(provider, directory, "auth", "status") : StartInfo(provider, directory, "login", "status");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Não foi possível abrir o CLI.");
        try
        {
            process.StandardInput.Close();
            var output = Task.WhenAll(process.StandardOutput.ReadToEndAsync(cancellationToken), process.StandardError.ReadToEndAsync(cancellationToken));
            await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(12), cancellationToken);
            var streams = await output;
            return process.ExitCode == 0 && (provider == AgentProvider.Codex || ClaudeAllowsThirdPartyAccess(streams[0]));
        }
        finally { Stop(process); }
    }

    internal static bool ClaudeAllowsThirdPartyAccess(string status)
    {
        try
        {
            using var json = JsonDocument.Parse(status);
            return CodexSession.ReadText(json.RootElement, "authMethod") is "api_key" or "api_key_helper" or "third_party";
        }
        catch (JsonException) { return false; }
    }

    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
