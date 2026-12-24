using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace VoicePTT;

/// <summary>Inhalt von config.json. Die Feldnamen der Grundeinstellungen sind absichtlich
/// identisch mit denen des alten Python-Clients, damit alte Konfigurationen weiter passen.</summary>
public class AppConfig
{
    [JsonPropertyName("gateway_url")] public string GatewayUrl { get; set; } = "http://127.0.0.1:8055";
    [JsonPropertyName("endpoint_type")] public string EndpointType { get; set; } = "gateway";
    [JsonPropertyName("model")] public string Model { get; set; } = "whisper-1";
    [JsonPropertyName("language")] public string Language { get; set; } = "";

    /// <summary>Taste des alten Clients. Wird beim ersten Start in das erste Profil übernommen
    /// und danach nur noch mitgeschrieben, damit eine parallel laufende Altversion sie findet.</summary>
    [JsonPropertyName("hotkey")] public string Hotkey { get; set; } = "f9";

    [JsonPropertyName("input_device")]
    [JsonConverter(typeof(LooseStringConverter))]
    public string InputDevice { get; set; }

    [JsonPropertyName("correct")] public bool Correct { get; set; } = true;
    [JsonPropertyName("insert_mode")] public string InsertMode { get; set; } = "paste";

    /// <summary>Tastenkuerzel, mit dem im Modus "paste" eingefuegt wird. Konsolen verstehen
    /// oft nur "shift+insert". Profile duerfen das ueberschreiben.</summary>
    [JsonPropertyName("paste_keys")] public string PasteKeys { get; set; } = "ctrl+v";

    /// <summary>Was aus einem Zeilenumbruch wird: "enter", "space" oder "shift+enter".</summary>
    [JsonPropertyName("newline")] public string Newline { get; set; } = "enter";
    [JsonPropertyName("restore_clipboard")] public bool RestoreClipboard { get; set; } = true;
    [JsonPropertyName("samplerate")] public int SampleRate { get; set; } = 16000;
    [JsonPropertyName("beep")] public bool Beep { get; set; } = true;
    [JsonPropertyName("beep_volume")] public double BeepVolume { get; set; } = 0.08;
    [JsonPropertyName("suppress_hotkey")] public bool SuppressHotkey { get; set; } = true;
    [JsonPropertyName("min_seconds")] public double MinSeconds { get; set; } = 0.3;

    // ---- ab Version 2.1: Nachbearbeitung im Client ----

    /// <summary>OpenAI-kompatibler Chat-Endpunkt, z. B. http://heimserver:8084/v1</summary>
    [JsonPropertyName("llm_url")] public string LlmUrl { get; set; } = "";

    [JsonPropertyName("llm_model")] public string LlmModel { get; set; } = "";
    [JsonPropertyName("llm_temperature")] public double LlmTemperature { get; set; }
    [JsonPropertyName("llm_timeout_seconds")] public int LlmTimeoutSeconds { get; set; } = 120;

    /// <summary>Wird unverändert in den Request gemischt - für serverspezifische Schalter.
    /// Ein Feld mit dem Wert null entfernt den vom Client gesetzten Schlüssel.</summary>
    [JsonPropertyName("llm_extra")] public JsonObject LlmExtra { get; set; } = new();

    /// <summary>Begriffe an Whisper durchreichen (nur bei endpoint_type "openai";
    /// das Gateway kennt das Feld nicht und bekommt es deshalb auch nicht).</summary>
    [JsonPropertyName("send_vocabulary_to_whisper")] public bool SendVocabularyToWhisper { get; set; } = true;

    /// <summary>Schreibt den fertigen Systemprompt ins Protokoll - hilft beim Feilen an den Anweisungen.</summary>
    [JsonPropertyName("log_prompts")] public bool LogPrompts { get; set; }

    // ---- ab Version 2.2: Aktualisierung ----

    /// <summary>Quellen fuer die Update-Beschreibung, der Reihe nach gefragt.
    /// Bewusst eine Liste: ein eigener Spiegel im Heimnetz laesst sich davorhaengen,
    /// ohne dass am Programm etwas geaendert werden muss. Leer schaltet die Suche ab.</summary>
    [JsonPropertyName("update_urls")] public List<string> UpdateUrls { get; set; } = new() { Updater.DefaultUrl };

    /// <summary>"notify" meldet neue Fassungen im Menue, "off" sucht gar nicht erst.</summary>
    [JsonPropertyName("update_check")] public string UpdateCheck { get; set; } = "notify";

    /// <summary>Abstand zwischen zwei Suchlaeufen in Stunden.</summary>
    [JsonPropertyName("update_hours")] public int UpdateHours { get; set; } = 6;

    /// <summary>Diese eine Fassung nicht mehr anbieten.</summary>
    [JsonPropertyName("update_skip")] public string UpdateSkip { get; set; } = "";

    // --- 2.3: Dienstsuche ---------------------------------------------------
    // Die Rechner bleiben, die Ports wandern beim Modellwechsel. Deshalb stehen
    // hier nur die Namen; gefunden wird der Dienst am Fingerabdruck.

    [JsonPropertyName("service_hosts")] public List<string> ServiceHosts { get; set; } = new();
    [JsonPropertyName("scan_from")] public int ScanFrom { get; set; } = 8000;
    [JsonPropertyName("scan_to")] public int ScanTo { get; set; } = 8100;
    [JsonPropertyName("auto_discover")] public bool AutoDiscover { get; set; } = true;

    /// <summary>Modelldateien, die per /load geladen werden koennen - Pfade auf dem Server.</summary>
    [JsonPropertyName("whisper_models")] public List<string> WhisperModels { get; set; } = new();

    /// <summary>Zuletzt geladene Modelldatei. whisper.cpp sagt von sich aus nicht, was
    /// gerade geladen ist, also schreibt das Programm es selbst mit - und weiss dadurch
    /// auch, wohin es nach einem misslungenen Wechsel zurueckkehren kann.</summary>
    [JsonPropertyName("whisper_model")] public string WhisperModel { get; set; } = "";

    [JsonIgnore] public bool CanDiscover => AutoDiscover && (ServiceHosts?.Count ?? 0) > 0;

    // --- 2.4: Spracherkennung auf diesem Rechner ----------------------------
    // Fuer unterwegs. Das Sprachmodell bleibt dabei aussen vor - korrigiert wird
    // nur zu Hause, unterwegs kommt der Rohtext. Besser roh als gar nichts.

    /// <summary>Dateiname des Modells in %LOCALAPPDATA%\VoicePTT\models, z. B.
    /// "ggml-large-v3-turbo-q5_0.bin". Leer heisst: keines geladen, kein Rueckfall moeglich.</summary>
    [JsonPropertyName("local_model")] public string LocalModel { get; set; } = "";

    /// <summary>"auto" nimmt die Grafikkarte, wenn eine taugt, sonst den Prozessor.
    /// "vulkan" erzwingt die Grafikkarte, "cpu" den Prozessor. Eine Aenderung wirkt
    /// erst nach einem Neustart: die Bibliothek laesst sich je Lauf nur einmal waehlen.</summary>
    [JsonPropertyName("local_backend")] public string LocalBackend { get; set; } = "auto";

    /// <summary>Bei unerreichbarem Whisper-Dienst von selbst auf diesen Rechner
    /// umschalten - und zurueck, sobald der Dienst wieder antwortet.</summary>
    [JsonPropertyName("local_fallback")] public bool LocalFallback { get; set; } = true;

    /// <summary>Rechenkerne fuer den Prozessorbetrieb. 0 waehlt selbst.</summary>
    [JsonPropertyName("local_threads")] public int LocalThreads { get; set; }

    /// <summary>Liegt das Modell wirklich da? Ohne Datei hilft der beste Rueckfall nichts.</summary>
    [JsonIgnore] public bool LocalReady =>
        !string.IsNullOrWhiteSpace(LocalModel) && File.Exists(Path.Combine(Paths.ModelDir, LocalModel));

    [JsonIgnore] public bool UpdateEnabled =>
        !string.Equals(UpdateCheck, "off", StringComparison.OrdinalIgnoreCase) &&
        (UpdateUrls?.Count ?? 0) > 0;

    [JsonPropertyName("vocabulary")] public List<VocabularyEntry> Vocabulary { get; set; }

    [JsonPropertyName("profiles")] public List<Profile> Profiles { get; set; }

    /// <summary>Die Adresse genuegt. Der Modellname ist seit 2.2 freiwillig - ohne ihn
    /// nimmt der Dienst, was gerade geladen ist. Wuerde er hier verlangt, schaltete ein
    /// geleertes Feld stillschweigend die ganze Korrektur ab.</summary>
    [JsonIgnore] public bool LlmConfigured => !string.IsNullOrWhiteSpace(LlmUrl);

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppConfig Load()
    {
        Paths.EnsureDirs();
        MigrateIfNeeded();

        if (File.Exists(Paths.ConfigPath))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(Paths.ConfigPath), Opts);
                if (cfg != null) return cfg.Sanitized();
            }
            catch (Exception ex)
            {
                Log.Write("Config-Fehler, nutze Standardwerte:", ex.Message);
                try { File.Copy(Paths.ConfigPath, Paths.ConfigPath + ".bad", true); } catch { }
            }
        }

        var fresh = new AppConfig().Sanitized();
        fresh.Save();
        return fresh;
    }

    /// <summary>Konfiguration der Vorgängerversion bzw. die mitgelieferte Vorlage übernehmen.</summary>
    private static void MigrateIfNeeded()
    {
        if (File.Exists(Paths.ConfigPath)) return;
        foreach (var src in new[] { Path.Combine(Paths.LocalDir, "config.json"), Paths.DefaultConfigPath })
        {
            if (!File.Exists(src)) continue;
            try
            {
                File.Copy(src, Paths.ConfigPath);
                Log.Write("Konfiguration übernommen aus", src);
                return;
            }
            catch (Exception ex) { Log.Write("Übernahme fehlgeschlagen:", src, ex.Message); }
        }
    }

    public AppConfig Sanitized()
    {
        if (SampleRate < 8000 || SampleRate > 48000) SampleRate = 16000;
        if (BeepVolume < 0) BeepVolume = 0;
        if (BeepVolume > 1) BeepVolume = 1;
        if (MinSeconds < 0) MinSeconds = 0;
        if (LlmTimeoutSeconds < 5) LlmTimeoutSeconds = 5;
        if (LlmTimeoutSeconds > 600) LlmTimeoutSeconds = 600;
        if (LlmTemperature < 0) LlmTemperature = 0;
        if (LlmTemperature > 2) LlmTemperature = 2;
        if (string.IsNullOrWhiteSpace(Hotkey)) Hotkey = "f9";
        if (string.IsNullOrWhiteSpace(GatewayUrl)) GatewayUrl = "http://127.0.0.1:8055";
        InsertMode = string.Equals(InsertMode, "type", StringComparison.OrdinalIgnoreCase) ? "type" : "paste";

        if (!KeyChord.IsValid(PasteKeys))
        {
            Log.Write("paste_keys \"" + (PasteKeys ?? "") + "\" unbrauchbar, nutze ctrl+v.");
            PasteKeys = "ctrl+v";
        }
        if (!NewlineModes.TryParse(Newline, out _))
        {
            if (!string.IsNullOrWhiteSpace(Newline))
                Log.Write("newline \"" + Newline + "\" unbekannt, nutze enter.");
            Newline = "enter";
        }
        EndpointType = WhisperModes.Key(WhisperModes.Parse(EndpointType));

        UpdateCheck = string.Equals(UpdateCheck, "off", StringComparison.OrdinalIgnoreCase) ? "off" : "notify";
        if (UpdateHours < 1) UpdateHours = 1;
        if (UpdateHours > 168) UpdateHours = 168;
        UpdateUrls ??= new List<string>();
        // Nur vollstaendige http(s)-Adressen; ein Tippfehler soll nicht jeden Start
        // mit einem Fehlversuch belasten.
        UpdateUrls.RemoveAll(u => !Uri.TryCreate((u ?? "").Trim(), UriKind.Absolute, out var p) ||
                                  (p.Scheme != Uri.UriSchemeHttp && p.Scheme != Uri.UriSchemeHttps));
        ServiceHosts ??= new List<string>();
        // Nur Rechnernamen, keine Adressen mit Schema oder Port: die setzt die Suche selbst.
        for (var i = 0; i < ServiceHosts.Count; i++)
        {
            var h = (ServiceHosts[i] ?? "").Trim();
            var s = h.IndexOf("://", StringComparison.Ordinal);
            if (s >= 0) h = h.Substring(s + 3);
            var p = h.IndexOf(':');
            if (p >= 0) h = h.Substring(0, p);
            ServiceHosts[i] = h.Trim('/');
        }
        ServiceHosts.RemoveAll(string.IsNullOrWhiteSpace);

        if (ScanFrom < 1) ScanFrom = 1;
        if (ScanTo > 65535) ScanTo = 65535;
        if (ScanTo < ScanFrom) (ScanFrom, ScanTo) = (ScanTo, ScanFrom);
        // Ein zu weiter Bereich macht aus der Suche einen Portscan ueber Minuten.
        if (ScanTo - ScanFrom > 1000)
        {
            Log.Write("Suchbereich", ScanFrom + "-" + ScanTo, "ist zu weit, kuerze auf 1000 Ports.");
            ScanTo = ScanFrom + 1000;
        }

        WhisperModels ??= new List<string>();
        WhisperModels.RemoveAll(string.IsNullOrWhiteSpace);

        // Im Direktbetrieb gibt es niemanden mehr, der statt des Clients korrigiert.
        // Lieber beim Start sagen als im Diktat merken.
        if (WhisperModes.Parse(EndpointType) != WhisperMode.Gateway && !LlmConfigured)
        {
            var betroffen = (Profiles ?? new List<Profile>())
                .Where(p => p.Active && (p.UsesGatewayCorrection || p.UsesLlm))
                .Select(p => p.Hotkey.ToUpperInvariant() + " \u00b7 " + p.Name)
                .ToList();
            if (betroffen.Count > 0)
                Log.Write("Achtung: ohne Gateway und ohne LLM bleibt der Text roh bei",
                          string.Join(", ", betroffen) + ".");
        }

        if (!string.IsNullOrWhiteSpace(UpdateSkip) && Updater.ParseVersion(UpdateSkip) == null)
        {
            Log.Write("update_skip \"" + UpdateSkip + "\" ist keine Versionsnummer, wird ignoriert.");
            UpdateSkip = "";
        }

        var backend = (LocalBackend ?? "").Trim().ToLowerInvariant();
        if (backend is not ("auto" or "vulkan" or "cpu"))
        {
            if (backend.Length > 0)
                Log.Write("local_backend \"" + LocalBackend + "\" ist unbekannt, nutzt \"auto\".");
            backend = "auto";
        }
        LocalBackend = backend;

        // Nur der Dateiname zaehlt; ein mitgegebener Pfad wuerde am falschen Ort suchen.
        if (!string.IsNullOrWhiteSpace(LocalModel))
        {
            var name = Path.GetFileName(LocalModel.Trim());
            if (name != LocalModel.Trim())
                Log.Write("local_model: nur der Dateiname zaehlt, aus \"" + LocalModel + "\" wird \"" + name + "\".");
            LocalModel = name;
        }
        if (LocalThreads < 0 || LocalThreads > 128) LocalThreads = 0;

        LlmExtra ??= new JsonObject();
        Vocabulary ??= VocabularyEntry.Defaults();
        Vocabulary.RemoveAll(v => v == null || string.IsNullOrWhiteSpace(v.Term));

        BuildProfilesIfMissing();
        foreach (var p in Profiles)
        {
            if (string.IsNullOrWhiteSpace(p.Hotkey)) p.Hotkey = "f9";
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = HotkeyNames.Display(p.Hotkey);
            var c = (p.Correction ?? "").ToLowerInvariant();
            p.Correction = c is "llm" or "gateway" or "none" ? c : "llm";
            if (p.BeepHz < 100 || p.BeepHz > 4000) p.BeepHz = 660;

            // Leer heisst immer "wie global eingestellt" - Unsinn wird geleert, nicht geraten.
            var im = (p.InsertMode ?? "").Trim().ToLowerInvariant();
            p.InsertMode = im is "paste" or "type" ? im : "";

            if (!string.IsNullOrWhiteSpace(p.PasteKeys) && !KeyChord.IsValid(p.PasteKeys))
            {
                Log.Write("Profil", p.Name, "- Einfuegekuerzel \"" + p.PasteKeys + "\" unbrauchbar, nutzt die allgemeine Einstellung.");
                p.PasteKeys = "";
            }
            if (!string.IsNullOrWhiteSpace(p.Newline) && !NewlineModes.TryParse(p.Newline, out _))
            {
                Log.Write("Profil", p.Name, "- newline \"" + p.Newline + "\" unbekannt, nutzt die allgemeine Einstellung.");
                p.Newline = "";
            }
        }
        DeactivateDuplicateHotkeys();

        // Die Taste des ersten aktiven Profils bleibt im alten Feld stehen, damit eine
        // parallel installierte Altversion dieselbe Taste benutzt.
        var first = Profiles.FirstOrDefault(p => p.Active);
        if (first != null) Hotkey = first.Hotkey;

        return this;
    }

    private void BuildProfilesIfMissing()
    {
        if (Profiles != null && Profiles.Count > 0)
        {
            Profiles.RemoveAll(p => p == null);
            if (Profiles.Count > 0) return;
        }

        Profiles = Profile.Defaults();

        // Was der Nutzer bisher eingestellt hatte, gilt weiter für das Diktat-Profil.
        var diktat = Profiles[0];
        diktat.Hotkey = Hotkey;
        if (!LlmConfigured) diktat.Correction = Correct ? "gateway" : "none";
        Log.Write("Profile angelegt, Diktat auf Taste", HotkeyNames.Display(diktat.Hotkey),
                  "Korrektur:", diktat.Correction);
    }

    /// <summary>Zwei Profile auf derselben Taste ergäben doppelte Aufnahmen - das zweite ruht.</summary>
    private void DeactivateDuplicateHotkeys()
    {
        var seen = new HashSet<uint>();
        foreach (var p in Profiles)
        {
            if (!p.Active) continue;
            var vk = HotkeyNames.ToVirtualKey(p.Hotkey);
            if (seen.Add(vk)) continue;
            p.Active = false;
            Log.Write("Profil", p.Name, "deaktiviert: Taste", HotkeyNames.Display(p.Hotkey), "ist doppelt belegt.");
        }
    }

    public void Save()
    {
        try
        {
            Paths.EnsureDirs();
            var tmp = Paths.ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts), new UTF8Encoding(false));
            File.Move(tmp, Paths.ConfigPath, true);
        }
        catch (Exception ex) { Log.Write("Config speichern fehlgeschlagen:", ex.Message); }
    }
}

/// <summary>input_device darf null, Zahl oder Text sein - wie im alten Client.</summary>
public sealed class LooseStringConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.TokenType switch
    {
        JsonTokenType.Null => null,
        JsonTokenType.String => r.GetString(),
        JsonTokenType.Number => r.TryGetInt64(out var l) ? l.ToString() : r.GetDouble().ToString("0"),
        JsonTokenType.True or JsonTokenType.False => null,
        _ => null,
    };

    public override void Write(Utf8JsonWriter w, string v, JsonSerializerOptions o)
    {
        if (string.IsNullOrEmpty(v)) w.WriteNullValue(); else w.WriteStringValue(v);
    }
}
