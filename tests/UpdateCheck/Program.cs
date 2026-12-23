// Prueft den Updater gegen einen winzigen eigenen HTTP-Server: Versionsvergleich,
// Aufloesung des Dateinamens, Pruefsumme, unbekanntes Beschreibungsformat.
// Aufruf: dotnet run -c Release
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using VoicePTT;

// Erst umlenken, dann alles andere: sonst landen Protokollzeilen und
// Testdownloads im echten Benutzerordner.
var spielwiese = Path.Combine(Path.GetTempPath(), "VoicePTT-Test-" + Environment.ProcessId);
Paths.RedirectLocalDir(spielwiese);

var fehler = 0;
void Pruefe(string was, bool erfuellt, string womit = "")
{
    Console.WriteLine((erfuellt ? "  ok   " : "  FEHLER ") + was + (womit.Length > 0 ? "  [" + womit + "]" : ""));
    if (!erfuellt) fehler++;
}

// Eine Datei, die als "Installer" dient. Inhalt egal, Pruefsumme nicht.
var inhalt = Encoding.UTF8.GetBytes("Das ist kein echter Installer, nur Bytes mit bekannter Pruefsumme.");
var summe = Convert.ToHexString(SHA256.HashData(inhalt)).ToLowerInvariant();

// --- Miniserver: beantwortet genau die Pfade, die der Test braucht. ---
// Absichtlich TcpListener statt HttpListener: letzterer verlangt unter Windows
// eine registrierte URL und liefe ohne Administratorrechte nicht.
var lauscher = new TcpListener(IPAddress.Loopback, 0);
lauscher.Start();
var port = ((IPEndPoint)lauscher.LocalEndpoint).Port;
var basis = "http://127.0.0.1:" + port + "/";
var antworten = new Dictionary<string, (string Typ, byte[] Rumpf)>();

_ = Task.Run(async () =>
{
    while (true)
    {
        TcpClient k;
        try { k = await lauscher.AcceptTcpClientAsync(); } catch { return; }
        _ = Task.Run(async () =>
        {
            using (k)
            {
                var strom = k.GetStream();
                var puffer = new byte[4096];
                var gelesen = await strom.ReadAsync(puffer);
                var kopf = Encoding.ASCII.GetString(puffer, 0, gelesen);
                var pfad = kopf.Split(' ').Skip(1).FirstOrDefault() ?? "/";

                var (typ, rumpf) = antworten.TryGetValue(pfad, out var a)
                    ? a : ("text/plain", Encoding.UTF8.GetBytes("nicht da"));
                var status = antworten.ContainsKey(pfad) ? "200 OK" : "404 Not Found";
                var h = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 " + status + "\r\nContent-Type: " + typ +
                    "\r\nContent-Length: " + rumpf.Length + "\r\nConnection: close\r\n\r\n");
                await strom.WriteAsync(h);
                await strom.WriteAsync(rumpf);
                await strom.FlushAsync();
            }
        });
    }
});

void Lege(string pfad, string text) =>
    antworten[pfad] = ("application/json", Encoding.UTF8.GetBytes(text));

antworten["/setup.exe"] = ("application/octet-stream", inhalt);

string Beschreibung(string version, string datei, string sha, int format = 1, string min = null) =>
    "{\"format\":" + format + ",\"version\":\"" + version + "\",\"file\":\"" + datei +
    "\",\"sha256\":\"" + sha + "\",\"size\":" + inhalt.Length + ",\"notes\":\"Testfassung\"" +
    (min == null ? "" : ",\"min_version\":\"" + min + "\"") + "}";

AppConfig Mit(string pfad) => new() { UpdateUrls = new List<string> { basis.TrimEnd('/') + pfad } };

var laufend = Updater.Current;
var neuer = new Version(laufend.Major, laufend.Minor, laufend.Build + 1).ToString(3);
var aelter = laufend.Build > 0
    ? new Version(laufend.Major, laufend.Minor, laufend.Build - 1).ToString(3)
    : new Version(Math.Max(laufend.Major - 1, 0), 0, 0).ToString(3);

Console.WriteLine("Laufende Fassung: " + Updater.CurrentText + "   Testserver: " + basis);

// 1. Neuere Fassung wird gefunden, der Dateiname relativ aufgeloest.
Lege("/neu.json", Beschreibung(neuer, "setup.exe", summe));
var r = await Updater.CheckAsync(Mit("/neu.json"));
Pruefe("neuere Fassung wird gefunden", r != null && r.VersionText == neuer);
Pruefe("Dateiname relativ aufgeloest", r != null && r.DownloadUrl == basis + "setup.exe",
       r?.DownloadUrl ?? "-");

// 2. Gleiche und aeltere Fassung: nichts zu tun.
Lege("/gleich.json", Beschreibung(Updater.CurrentText, "setup.exe", summe));
Pruefe("gleiche Fassung wird nicht angeboten", await Updater.CheckAsync(Mit("/gleich.json")) == null);
Lege("/alt.json", Beschreibung(aelter, "setup.exe", summe));
Pruefe("aeltere Fassung wird nicht angeboten", await Updater.CheckAsync(Mit("/alt.json")) == null);

// 3. Unbekanntes Format wird abgelehnt statt falsch gedeutet.
Lege("/format.json", Beschreibung(neuer, "setup.exe", summe, format: 2));
Pruefe("unbekanntes Format wird abgelehnt", await Updater.CheckAsync(Mit("/format.json")) == null);

// 4. min_version groesser als die laufende Fassung: nicht anbieten.
Lege("/min.json", Beschreibung(neuer, "setup.exe", summe, min: neuer));
Pruefe("zu hohe min_version wird abgelehnt", await Updater.CheckAsync(Mit("/min.json")) == null);

// 5. Keine Quelle erreichbar: null, keine Ausnahme.
Pruefe("tote Quelle wirft nicht", await Updater.CheckAsync(Mit("/gibtsnicht.json")) == null);
Pruefe("leere Liste wirft nicht", await Updater.CheckAsync(new AppConfig { UpdateUrls = new List<string>() }) == null);

// 6. Download: richtige Pruefsumme wird angenommen.
try
{
    var datei = await Updater.DownloadAsync(r);
    Pruefe("Download mit richtiger Pruefsumme", File.Exists(datei) && new FileInfo(datei).Length == inhalt.Length);
    File.Delete(datei);
}
catch (Exception ex) { Pruefe("Download mit richtiger Pruefsumme", false, ex.GetBaseException().Message); }

// 7. Falsche Pruefsumme: Download muss scheitern und darf nichts hinterlassen.
Lege("/falsch.json", Beschreibung(neuer, "setup.exe", new string('a', 64)));
var falsch = await Updater.CheckAsync(Mit("/falsch.json"));
var geworfen = false;
try { await Updater.DownloadAsync(falsch); }
catch { geworfen = true; }
Pruefe("falsche Pruefsumme laesst den Download scheitern", geworfen);
Pruefe("keine Reste im Updateordner",
       !Directory.Exists(Updater.UpdateDir) || Directory.GetFiles(Updater.UpdateDir).Length == 0,
       Directory.Exists(Updater.UpdateDir)
           ? string.Join(", ", Directory.GetFiles(Updater.UpdateDir).Select(Path.GetFileName)) : "kein Ordner");

// 8. Fehlende Pruefsumme ist kein Freibrief.
Lege("/ohne.json", Beschreibung(neuer, "setup.exe", ""));
var ohne = await Updater.CheckAsync(Mit("/ohne.json"));
geworfen = false;
try { await Updater.DownloadAsync(ohne); }
catch { geworfen = true; }
Pruefe("fehlende Pruefsumme laesst den Download scheitern", geworfen);

try { Directory.Delete(spielwiese, true); } catch { }

Console.WriteLine(fehler == 0 ? "OK: alle Pruefungen bestanden." : "FEHLER: " + fehler + " Pruefung(en) gescheitert.");
return fehler == 0 ? 0 : 1;
