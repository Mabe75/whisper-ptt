using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace VoicePTT;

/// <summary>Sucht neue Fassungen, laedt sie und startet das Setup.
///
/// Die Beschreibungsdatei liegt beim Release und nennt Version, Dateiname und
/// Pruefsumme. Heruntergeladen wird nur, was zur Pruefsumme passt - ein halber
/// Installer darf nie gestartet werden. Installiert wird erst auf Klick.</summary>
public static class Updater
{
    /// <summary>Fester Pfad auf das jeweils neueste Release. GitHub leitet selbst
    /// auf die aktuelle Fassung um, das Programm muss sie nicht kennen.</summary>
    public const string DefaultUrl =
        "https://github.com/Mabe75/whisper-ptt/releases/latest/download/update.json";

    /// <summary>Hoechste Fassung der Beschreibungsdatei, die dieses Programm versteht.</summary>
    private const int KnownFormat = 1;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>Die laufende Fassung, auf drei Stellen gekuerzt (2.2.0.0 -> 2.2.0).
    /// Bewusst die eigene Assembly und nicht die aufrufende: So stimmt die Nummer
    /// auch, wenn ein Testprogramm das Programm einbindet.</summary>
    public static Version Current { get; } = Shorten(
        typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static string CurrentText => Current.ToString(3);

    /// <summary>Ein gefundenes Release.</summary>
    public sealed class Release
    {
        public Version Version { get; init; }
        public string DownloadUrl { get; init; }
        public string Sha256 { get; init; }
        public long Size { get; init; }
        public string Notes { get; init; }
        public Version MinVersion { get; init; }

        public string VersionText => Version.ToString(3);
    }

    /// <summary>Fragt die Quellen der Reihe nach, bis eine antwortet. Liefert null,
    /// wenn nichts Neueres bereitsteht oder keine Quelle erreichbar war.</summary>
    public static async Task<Release> CheckAsync(AppConfig cfg, CancellationToken ct = default)
    {
        foreach (var url in cfg.UpdateUrls ?? new List<string>())
        {
            Release release;
            try
            {
                release = await FetchAsync(url, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write("Update: Quelle nicht erreichbar:", url, "-", ex.GetBaseException().Message);
                continue;
            }

            if (release == null) continue;

            if (release.Version <= Current)
            {
                Log.Write("Update: angeboten wird", release.VersionText + ",",
                          "laufend ist", CurrentText + " - nichts zu tun.");
                return null;
            }

            if (release.MinVersion != null && Current < release.MinVersion)
            {
                Log.Write("Update:", release.VersionText, "setzt mindestens",
                          release.MinVersion.ToString(3), "voraus - bitte von Hand installieren.");
                return null;
            }

            Log.Write("Update: Fassung", release.VersionText, "steht bereit (laufend", CurrentText + ").");
            return release;
        }
        return null;
    }

    private static async Task<Release> FetchAsync(string url, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));

        using var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var raw = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(raw);
        var root = doc.RootElement;

        var format = Int(root, "format", 1);
        if (format > KnownFormat)
        {
            Log.Write("Update: Beschreibung in Fassung", format.ToString(),
                      "- dieses Programm versteht nur", KnownFormat.ToString() + ".");
            return null;
        }

        var version = ParseVersion(Text(root, "version"));
        if (version == null)
        {
            Log.Write("Update: Beschreibung ohne brauchbare Versionsnummer.");
            return null;
        }

        var file = Text(root, "file");
        if (string.IsNullOrWhiteSpace(file)) file = "VoicePTT-Setup.exe";

        return new Release
        {
            Version = version,
            // Ein blosser Dateiname wird relativ zur Beschreibung aufgeloest; damit
            // funktioniert dieselbe Datei bei GitHub wie auf einem eigenen Server.
            DownloadUrl = new Uri(new Uri(url), file).ToString(),
            Sha256 = (Text(root, "sha256") ?? "").Trim().ToLowerInvariant(),
            Size = Int(root, "size", 0),
            Notes = (Text(root, "notes") ?? "").Trim(),
            MinVersion = ParseVersion(Text(root, "min_version")),
        };
    }

    /// <summary>Laedt den Installer und prueft die Pruefsumme. Eine bereits
    /// vorhandene, unversehrte Datei wird wiederverwendet.</summary>
    public static async Task<string> DownloadAsync(Release release, CancellationToken ct = default)
    {
        Directory.CreateDirectory(UpdateDir);
        var ziel = Path.Combine(UpdateDir, "VoicePTT-Setup-" + release.VersionText + ".exe");

        if (File.Exists(ziel) && Matches(ziel, release.Sha256))
        {
            Log.Write("Update: Installer lag schon bereit:", ziel);
            return ziel;
        }

        var temp = ziel + ".teil";
        try
        {
            using (var resp = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                                        .ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                using var quelle = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var datei = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
                await quelle.CopyToAsync(datei, 81920, ct).ConfigureAwait(false);
            }

            if (release.Size > 0)
            {
                var ist = new FileInfo(temp).Length;
                if (ist != release.Size)
                    throw new InvalidOperationException(
                        "Groesse weicht ab: " + ist + " statt " + release.Size + " Bytes.");
            }

            if (!Matches(temp, release.Sha256))
                throw new InvalidOperationException("Pruefsumme stimmt nicht.");

            if (File.Exists(ziel)) File.Delete(ziel);
            File.Move(temp, ziel);
            Log.Write("Update: Installer", release.VersionText, "geladen und geprueft.");
            AufraeumenAusser(ziel);
            return ziel;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            throw;
        }
    }

    /// <summary>Startet das Setup still. Das Setup beendet das laufende Programm
    /// selbst und startet es danach wieder - deshalb beendet sich hier nichts.</summary>
    public static void StartInstaller(string setupPath)
    {
        var p = new System.Diagnostics.ProcessStartInfo(setupPath)
        {
            Arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            UseShellExecute = true,
        };
        System.Diagnostics.Process.Start(p);
        Log.Write("Update: Setup gestartet:", Path.GetFileName(setupPath));
    }

    public static string UpdateDir => Path.Combine(Paths.LocalDir, "updates");

    // ---------------- Kleinkram ----------------

    private static bool Matches(string pfad, string erwartet)
    {
        if (string.IsNullOrWhiteSpace(erwartet))
        {
            // Ohne Pruefsumme laesst sich nichts pruefen. Das ist ein Fehler in der
            // Beschreibung, kein Grund, eine ungepruefte Datei zu starten.
            Log.Write("Update: Beschreibung nennt keine Pruefsumme.");
            return false;
        }
        try
        {
            using var s = File.OpenRead(pfad);
            var ist = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
            if (ist == erwartet.Trim().ToLowerInvariant()) return true;
            Log.Write("Update: Pruefsumme weicht ab.");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write("Update: Pruefsumme nicht zu bilden:", ex.GetBaseException().Message);
            return false;
        }
    }

    /// <summary>Haelt den Ordner klein: alles ausser der eben geprueften Datei fliegt raus.</summary>
    private static void AufraeumenAusser(string behalten)
    {
        try
        {
            foreach (var f in Directory.GetFiles(UpdateDir))
                if (!string.Equals(f, behalten, StringComparison.OrdinalIgnoreCase))
                    File.Delete(f);
        }
        catch (Exception ex) { Log.Write("Update: Aufraeumen fehlgeschlagen:", ex.GetBaseException().Message); }
    }

    private static Version Shorten(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>"2.2.0" oder "v2.2.0" - alles andere ergibt null.</summary>
    public static Version ParseVersion(string s)
    {
        s = (s ?? "").Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        return Version.TryParse(s, out var v) && v.Major >= 0 ? Shorten(v) : null;
    }

    private static string Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static long Int(JsonElement root, string name, long fallback) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number &&
        e.TryGetInt64(out var v) ? v : fallback;
}
