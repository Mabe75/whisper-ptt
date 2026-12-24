using System.Diagnostics;

namespace VoicePTT;

/// <summary>Feste Ablageorte. Das Programmverzeichnis ist schreibgeschuetzt,
/// Konfiguration und Log liegen deshalb im Benutzerprofil.</summary>
public static class Paths
{
    public static string AppDir => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    public static string ExePath => Path.Combine(AppDir, "VoicePTT.exe");

    /// <summary>%APPDATA%\VoicePTT</summary>
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VoicePTT");

    private static readonly string LocalDefault = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoicePTT");

    private static string _localOverride;

    /// <summary>%LOCALAPPDATA%\VoicePTT (auch der Ort der alten Python-Installation)</summary>
    public static string LocalDir => _localOverride ?? LocalDefault;

    /// <summary>Nur fuer Tests: legt Protokoll und Update-Ordner woanders hin, damit
    /// ein Testlauf weder das Protokoll des Benutzers vollschreibt noch einen
    /// bereitliegenden Installer wegraeumt.</summary>
    public static void RedirectLocalDir(string pfad)
    {
        _localOverride = pfad;
        Directory.CreateDirectory(pfad);
    }

    /// <summary>%LOCALAPPDATA%\VoicePTT\models - die Spracherkennungsmodelle fuer
    /// unterwegs. Bewusst nicht im Programmverzeichnis: sie ueberleben so jede
    /// Aktualisierung und muessen nicht erneut geladen werden.</summary>
    public static string ModelDir => Path.Combine(LocalDir, "models");

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string LogPath => Path.Combine(LocalDir, "client.log");
    public static string DefaultConfigPath => Path.Combine(AppDir, "config.default.json");

    public static void EnsureDirs()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LocalDir);
    }

    public static void OpenInShell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("OpenInShell fehlgeschlagen:", path, ex.Message); }
    }
}
