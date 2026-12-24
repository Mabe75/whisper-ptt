// Prueft die drei Betriebsarten: welche Adresse angesprochen wird, wie mehrzeilige
// Antworten zusammengezogen werden und ob ServiceProbe die Dienste auseinanderhaelt.
// Aufruf: dotnet run -c Release
using System.Net;
using System.Net.Sockets;
using System.Text;
using VoicePTT;

Paths.RedirectLocalDir(Path.Combine(Path.GetTempPath(), "VoicePTT-Test-" + Environment.ProcessId));

var fehler = 0;
void Pruefe(string was, bool erfuellt, string womit = "")
{
    Console.WriteLine((erfuellt ? "  ok   " : "  FEHLER ") + was + (womit.Length > 0 ? "  [" + womit + "]" : ""));
    if (!erfuellt) fehler++;
}

// ---------------- Adressen ----------------

static AppConfig Cfg(string url, string art) => new() { GatewayUrl = url, EndpointType = art };

Console.WriteLine("Adressen:");
Pruefe("gateway  -> /api/transcribe",
       Transcriber.BuildUrl(Cfg("http://h:8055", "gateway")) == "http://h:8055/api/transcribe",
       Transcriber.BuildUrl(Cfg("http://h:8055", "gateway")));
Pruefe("openai   -> /v1/audio/transcriptions",
       Transcriber.BuildUrl(Cfg("http://h:8000", "openai")) == "http://h:8000/v1/audio/transcriptions");
Pruefe("openai mit /v1 wird nicht verdoppelt",
       Transcriber.BuildUrl(Cfg("http://h:8000/v1", "openai")) == "http://h:8000/v1/audio/transcriptions",
       Transcriber.BuildUrl(Cfg("http://h:8000/v1", "openai")));
Pruefe("whispercpp -> /inference",
       Transcriber.BuildUrl(Cfg("http://h:8090", "whispercpp")) == "http://h:8090/inference");
Pruefe("whispercpp mit Route wird nicht verdoppelt",
       Transcriber.BuildUrl(Cfg("http://h:8090/inference", "whispercpp")) == "http://h:8090/inference");
Pruefe("Schraegstrich am Ende stoert nicht",
       Transcriber.BuildUrl(Cfg("http://h:8090/", "whispercpp")) == "http://h:8090/inference");
Pruefe("unbekannte Art faellt auf gateway zurueck",
       Transcriber.BuildUrl(Cfg("http://h:1", "quatsch")) == "http://h:1/api/transcribe");

// ---------------- Konfiguration ----------------

Console.WriteLine("Konfiguration:");
foreach (var (ein, aus) in new[] { ("gateway", "gateway"), ("openai", "openai"), ("whispercpp", "whispercpp"),
                                   ("WhisperCpp", "whispercpp"), ("whisper.cpp", "whispercpp"),
                                   ("", "gateway"), ("bloedsinn", "gateway") })
{
    var c = new AppConfig { EndpointType = ein }.Sanitized();
    Pruefe("endpoint_type \"" + ein + "\" -> " + aus, c.EndpointType == aus, c.EndpointType);
}

Console.WriteLine("LLM gilt als eingerichtet:");
Pruefe("Adresse allein genuegt",
       new AppConfig { LlmUrl = "http://h:8084/v1", LlmModel = "" }.Sanitized().LlmConfigured);
Pruefe("Adresse mit Modellname ebenso",
       new AppConfig { LlmUrl = "http://h:8084/v1", LlmModel = "qwen4-q6" }.Sanitized().LlmConfigured);
Pruefe("ohne Adresse nicht",
       !new AppConfig { LlmUrl = "", LlmModel = "qwen4-q6" }.Sanitized().LlmConfigured);

// ---------------- Mehrzeilige Antworten ----------------

Console.WriteLine("Zusammenziehen:");
Pruefe("Umbruch wird zum Leerzeichen",
       Transcriber.OneLine("Erster Teil.\n Zweiter Teil.") == "Erster Teil. Zweiter Teil.",
       Transcriber.OneLine("Erster Teil.\n Zweiter Teil."));
Pruefe("fuehrende und doppelte Abstaende verschwinden",
       Transcriber.OneLine("  a   b \r\n  c  ") == "a b c",
       Transcriber.OneLine("  a   b \r\n  c  "));
Pruefe("leerer Text bleibt leer", Transcriber.OneLine("") == "" && Transcriber.OneLine(null) == "");

// ---------------- Dienste auseinanderhalten ----------------

var antworten = new Dictionary<string, string>();
var lauscher = new TcpListener(IPAddress.Loopback, 0);
lauscher.Start();
var port = ((IPEndPoint)lauscher.LocalEndpoint).Port;
var basis = "http://127.0.0.1:" + port;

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
                var n = await strom.ReadAsync(puffer);
                var kopfzeile = Encoding.ASCII.GetString(puffer, 0, n);
                var stuecke = kopfzeile.Split(' ');
                var methode = stuecke.FirstOrDefault() ?? "GET";
                var pfad = stuecke.Skip(1).FirstOrDefault() ?? "/";

                // Den Rumpf abholen, sonst bricht die Gegenseite die Verbindung ab.
                var marke = kopfzeile.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                var laenge = 0;
                foreach (var zeile in kopfzeile.Split("\r\n"))
                    if (zeile.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(zeile.Substring(15).Trim(), out laenge);
                var schon = marke >= 0 ? n - (marke + 4) : 0;
                while (schon < laenge) schon += await strom.ReadAsync(puffer);

                var da = antworten.TryGetValue(methode + " " + pfad, out var rumpf) ||
                         antworten.TryGetValue(pfad, out rumpf);
                var bytes = Encoding.UTF8.GetBytes(da ? rumpf : "weg");
                var kopf = Encoding.ASCII.GetBytes("HTTP/1.1 " + (da ? "200 OK" : "404 Not Found") +
                    "\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: " + bytes.Length +
                    "\r\nConnection: close\r\n\r\n");
                await strom.WriteAsync(kopf);
                await strom.WriteAsync(bytes);
                await strom.FlushAsync();
            }
        });
    }
});

Console.WriteLine("Dienste erkennen:");

antworten.Clear();
Pruefe("tote Adresse -> Unknown", await ServiceProbe.IdentifyAsync(basis, 1500) == ServiceKind.Unknown);

antworten["/"] = "<html><head><title>Whisper.cpp Server</title></head><body>ggml-large-v3-turbo.bin</body></html>";
Pruefe("Titel -> WhisperCpp", await ServiceProbe.IdentifyAsync(basis, 1500) == ServiceKind.WhisperCpp);
var text = await ServiceProbe.DescribeAsync(basis, 1500);
Pruefe("Beschreibung nennt das Modell", text.Contains("ggml-large-v3-turbo.bin"), text);

antworten.Clear();
antworten["/api/status"] = "{\"whisper_running\":true,\"active_model\":\"ggml-large-v3-turbo.bin\"}";
Pruefe("/api/status -> Gateway", await ServiceProbe.IdentifyAsync(basis, 1500) == ServiceKind.Gateway);

antworten.Clear();
antworten["/v1/models"] = "{\"data\":[{\"id\":\"qwen4-q6\"}]}";
Pruefe("Modellliste -> Llm", await ServiceProbe.IdentifyAsync(basis, 1500) == ServiceKind.Llm);
text = await ServiceProbe.DescribeAsync(basis, 1500);
Pruefe("Beschreibung nennt die Modellkennung", text.Contains("qwen4-q6"), text);

antworten.Clear();
antworten["/"] = "<html><title>Irgendeine Weboberflaeche</title></html>";
Pruefe("fremder Webdienst -> Unknown", await ServiceProbe.IdentifyAsync(basis, 1500) == ServiceKind.Unknown);

antworten.Clear();
antworten["/v1/models"] = "{\"data\":[]}";
Pruefe("leere Modellliste zaehlt nicht", await ServiceProbe.IdentifyAsync(basis, 1500) == ServiceKind.Unknown);

// ---------------- Sprachmodell von Sprachausgabe unterscheiden ----------------

Console.WriteLine("Sprachmodell bestaetigen:");

antworten.Clear();
antworten["/v1/models"] = "{\"data\":[{\"id\":\"DE_M_23_stuttgart-west_tim\"}]}";
antworten["POST /v1/chat/completions"] = "";   // nicht vorhanden -> 404 wie ein Dienst ohne Chat
Pruefe("Stimmenliste allein genuegt nicht", !await ServiceProbe.ChatWorksAsync(basis, 3000));

antworten.Clear();
antworten["/v1/models"] = "{\"data\":[{\"id\":\"qwen4-q6\"}]}";
antworten["POST /v1/chat/completions"] =
    "{\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"\"}}]}";
Pruefe("echte Antwort zaehlt", await ServiceProbe.ChatWorksAsync(basis, 5000));

antworten["POST /v1/chat/completions"] = "{\"choices\":[]}";
Pruefe("leere Auswahl zaehlt nicht", !await ServiceProbe.ChatWorksAsync(basis, 5000));

// ---------------- Suche ----------------

Console.WriteLine("Suche:");

static AppConfig Suchfeld(int port) => new AppConfig
{
    ServiceHosts = new List<string> { "127.0.0.1" },
    ScanFrom = port,
    ScanTo = port,
}.Sanitized();

antworten.Clear();
antworten["/"] = "<html><title>Whisper.cpp Server</title></html>";
var funde = await ServiceFinder.ScanAsync(Suchfeld(port));
Pruefe("findet whisper.cpp", funde.Count == 1 && funde[0].Kind == ServiceKind.WhisperCpp,
       string.Join(", ", funde));

antworten.Clear();
antworten["/v1/models"] = "{\"data\":[{\"id\":\"DE_M_23_stuttgart-west_tim\"}]}";
funde = await ServiceFinder.ScanAsync(Suchfeld(port));
Pruefe("uebergeht die Sprachausgabe", funde.Count == 0, string.Join(", ", funde));

antworten["POST /v1/chat/completions"] = "{\"choices\":[{\"index\":0,\"message\":{\"content\":\"\"}}]}";
funde = await ServiceFinder.ScanAsync(Suchfeld(port));
Pruefe("findet das Sprachmodell", funde.Count == 1 && funde[0].Kind == ServiceKind.Llm,
       string.Join(", ", funde));
Pruefe("Fund nennt Rechner und Port",
       funde.Count == 1 && funde[0].Host == "127.0.0.1" && funde[0].Port == port);

var leer = await ServiceFinder.ScanAsync(new AppConfig().Sanitized());
Pruefe("ohne Rechnerliste wird nicht gesucht", leer.Count == 0);

// ---------------- Suchbereich ----------------

Console.WriteLine("Suchbereich:");
var c1 = new AppConfig { ServiceHosts = new List<string> { "http://spark2:8090/", " spark1 ", "" } }.Sanitized();
Pruefe("Adressen werden auf Rechnernamen gekuerzt",
       c1.ServiceHosts.Count == 2 && c1.ServiceHosts[0] == "spark2" && c1.ServiceHosts[1] == "spark1",
       string.Join("|", c1.ServiceHosts));
var c2 = new AppConfig { ScanFrom = 9000, ScanTo = 8000 }.Sanitized();
Pruefe("verdrehter Bereich wird getauscht", c2.ScanFrom == 8000 && c2.ScanTo == 9000);
var c3 = new AppConfig { ScanFrom = 1, ScanTo = 65535 }.Sanitized();
Pruefe("zu weiter Bereich wird gekuerzt", c3.ScanTo - c3.ScanFrom == 1000, c3.ScanFrom + "-" + c3.ScanTo);

// ---------------- Erkennung auf diesem Rechner (2.4) ----------------

Console.WriteLine();
Console.WriteLine("Erkennung auf diesem Rechner:");

Pruefe("local -> keine Adresse",
       Transcriber.BuildUrl(Cfg("http://h:8090", "local")) == "",
       "\"" + Transcriber.BuildUrl(Cfg("http://h:8090", "local")) + "\"");
Pruefe("\"local\" wird erkannt", WhisperModes.Parse("local") == WhisperMode.Local);
Pruefe("\"lokal\" wird erkannt", WhisperModes.Parse("lokal") == WhisperMode.Local);
Pruefe("\"offline\" wird erkannt", WhisperModes.Parse("offline") == WhisperMode.Local);
Pruefe("Schluessel heisst local", WhisperModes.Key(WhisperMode.Local) == "local");

var l1 = new AppConfig { EndpointType = "Lokal" }.Sanitized();
Pruefe("endpoint_type \"Lokal\" wird zu \"local\"", l1.EndpointType == "local", l1.EndpointType);

var l2 = new AppConfig { LocalBackend = "quatsch" }.Sanitized();
Pruefe("unbekanntes Backend faellt auf auto zurueck", l2.LocalBackend == "auto", l2.LocalBackend);
var l3 = new AppConfig { LocalBackend = " VULKAN " }.Sanitized();
Pruefe("Backend wird normiert", l3.LocalBackend == "vulkan", l3.LocalBackend);
var l4 = new AppConfig { LocalBackend = "" }.Sanitized();
Pruefe("leeres Backend wird auto", l4.LocalBackend == "auto", l4.LocalBackend);

var l5 = new AppConfig { LocalModel = @"C:\irgendwo\ggml-small-q5_1.bin" }.Sanitized();
Pruefe("vom Modell bleibt nur der Dateiname", l5.LocalModel == "ggml-small-q5_1.bin", l5.LocalModel);

var l6 = new AppConfig { LocalThreads = -5 }.Sanitized();
var l7 = new AppConfig { LocalThreads = 999 }.Sanitized();
Pruefe("unsinnige Kernzahl wird 0 (waehlt selbst)", l6.LocalThreads == 0 && l7.LocalThreads == 0);

// Ohne Datei hilft der beste Rueckfall nichts - genau das muss LocalReady merken.
Pruefe("ohne Eintrag nicht bereit", !new AppConfig { LocalModel = "" }.LocalReady);
Pruefe("Eintrag ohne Datei macht nicht bereit",
       !new AppConfig { LocalModel = "gibtsnicht.bin" }.LocalReady);

Directory.CreateDirectory(Paths.ModelDir);
var schein = Path.Combine(Paths.ModelDir, "ggml-small-q5_1.bin");
File.WriteAllText(schein, "kein echtes Modell, nur fuer diese Pruefung");
Pruefe("Eintrag mit Datei macht bereit",
       new AppConfig { LocalModel = "ggml-small-q5_1.bin" }.LocalReady);
Pruefe("Installed() findet die Datei",
       LocalWhisper.Installed().Contains("ggml-small-q5_1.bin"),
       string.Join("|", LocalWhisper.Installed()));
Pruefe("Modellordner liegt unter LocalDir",
       Paths.ModelDir.StartsWith(Paths.LocalDir), Paths.ModelDir);

Pruefe("Katalog kennt das grosse Modell",
       ModelStore.Find("ggml-large-v3-turbo-q5_0.bin") != null);
Pruefe("Katalog ist bei unbekanntem Namen still",
       ModelStore.Find("ggml-phantasie.bin") == null);
Pruefe("mit Grafikkarte wird das grosse vorgeschlagen",
       ModelStore.Suggested(true).File == "ggml-large-v3-turbo-q5_0.bin",
       ModelStore.Suggested(true).File);
Pruefe("ohne Grafikkarte das kleine",
       ModelStore.Suggested(false).File == "ggml-small-q5_1.bin",
       ModelStore.Suggested(false).File);
Pruefe("Groessenangabe ist lesbar",
       ModelStore.Find("ggml-small-q5_1.bin").SizeText == "181 MB",
       ModelStore.Find("ggml-small-q5_1.bin").SizeText);
Pruefe("Modell loeschen raeumt die Datei weg",
       ModelStore.Remove("ggml-small-q5_1.bin") == "" && !File.Exists(schein));

try { Directory.Delete(Paths.LocalDir, true); } catch { }

Console.WriteLine(fehler == 0 ? "OK: alle Pruefungen bestanden." : "FEHLER: " + fehler + " Pruefung(en) gescheitert.");
return fehler == 0 ? 0 : 1;
