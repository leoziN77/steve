using System.IO;
using Microsoft.Win32;

namespace Steve;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Entry = "Steve.DynamicIsland";

    public static bool Enabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Entry) is string;
    }

    public static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(Entry, throwOnMissingValue: false);
            return;
        }

        var executable = Environment.ProcessPath ?? throw new IOException("O caminho da Steve não está disponível.");
        if (!Path.GetFileName(executable).Equals("Steve.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Abra o arquivo Steve.exe para ativar a inicialização automática.");

        var command = $"\"{executable}\" --startup";
        if (command.Length > 260)
            throw new IOException("Mova a Steve para uma pasta com um caminho mais curto.");
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        run.SetValue(Entry, command, RegistryValueKind.String);
    }
}
