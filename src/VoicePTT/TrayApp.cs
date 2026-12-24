using System.Diagnostics;
using System.Reflection;

namespace VoicePTT;

/// <summary>Tray-Symbol, Menü und der eigentliche Push-to-Talk-Ablauf.</summary>
public sealed class TrayApp : ApplicationContext
{
    private readonly AppConfig _cfg;
    private readonly Form _sync;
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly HotkeyHook _hook;
    private readonly Recorder _rec = new();
    private EventWaitHandle _quitEvent;
    private RegisteredWaitHandle _quitWait;
    private Profile _running;
    private bool _busy;

    // Aktualisierung
    private readonly System.Windows.Forms.Timer _updateTimer = new();
    private Updater.Release _update;
    private string _updateFile;
    private string _announced = "";
    private bool _updateRunning;

    // Zustand der Dienste - heute das Wichtigste am Menue: Ein toter Port soll
    // sichtbar sein, nicht erst beim ersten Diktat auffallen.
    private string _healthGateway = "wird geprüft...";
    private bool _searchRunning;

    /// <summary>Laeuft das Diktat gerade auf diesem Rechner, weil kein Dienst antwortet?
    /// Bewusst nur zur Laufzeit: die Konfiguration behaelt den Heimweg, sonst faende
    /// das Programm nach der Rueckkehr nicht mehr zurueck.</summary>
    private bool _lokalAushilfe;

    /// <summary>War das Sprachmodell bei der letzten Pruefung weg? Dann wird es beim
    /// Diktat uebersprungen, statt in jeden Zeitablauf zu laufen.</summary>
    private bool _llmWeg;

    private bool _modellLaedt;
    private int _modellProzent;
    private List<ServiceFinder.Fund> _funde = new();
    private string _healthLlm = "wird geprüft...";

    public TrayApp(AppConfig cfg)
    {
        _cfg = cfg;

        // Unsichtbares Fenster: erzeugt Fensterhandle und WinForms-SynchronizationContext.
        _sync = new Form
        {
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            StartPosition = FormStartPosition.Manual,
            Location = new Point(-32000, -32000),
            Size = new Size(1, 1),
        };
        _ = _sync.Handle;

        _menu = new ContextMenuStrip { ShowImageMargin = false };
        _menu.Opening += (_, _) => BuildMenu();

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Visible = true,
            Text = "Voice Push-to-Talk",
            ContextMenuStrip = _menu,
        };
        _icon.DoubleClick += (_, _) => OpenWebUi();

        _hook = new HotkeyHook(SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext());
        _hook.Suppress = _cfg.SuppressHotkey;
        _hook.SetProfiles(_cfg.Profiles);
        _hook.Pressed += OnPressed;
        _hook.Released += OnReleased;
        _hook.Install();

        RegisterQuitSignal();

        UpdateTooltip();
        Log.Write("Bereit. Gateway=" + _cfg.GatewayUrl, "Modus=" + _cfg.EndpointType,
                  "LLM=" + (_cfg.LlmConfigured
                      ? _cfg.LlmUrl + (string.IsNullOrWhiteSpace(_cfg.LlmModel) ? "" : " (" + _cfg.LlmModel + ")")
                      : "nicht konfiguriert"));

        // Nur die Profile nennen, die vom allgemeinen Einfuegeweg abweichen - sonst
        // steht bei jedem Start dieselbe Zeile vierfach im Protokoll.
        foreach (var p in _cfg.Profiles.Where(p => p.Active &&
                     (!string.IsNullOrWhiteSpace(p.InsertMode) ||
                      !string.IsNullOrWhiteSpace(p.PasteKeys) ||
                      !string.IsNullOrWhiteSpace(p.Newline))))
            Log.Write(p.ToString(), "-", TextInserter.Describe(_cfg, p));

        StartBackgroundChecks();
    }

    // ---------------- Dienste und Aktualisierung ----------------

    /// <summary>Beides laeuft bewusst verzoegert und im Hintergrund: Die Taste darf
    /// nie auf das Netz warten.</summary>
    private void StartBackgroundChecks()
    {
        var erst = new System.Windows.Forms.Timer { Interval = 2000 };
        erst.Tick += (_, _) => { erst.Stop(); erst.Dispose(); _ = CheckHealthAsync(false); };
        erst.Start();

        if (!_cfg.UpdateEnabled)
        {
            Log.Write("Update: Suche ist abgeschaltet.");
            return;
        }

        // Erster Lauf nach einer Minute, danach im eingestellten Abstand.
        _updateTimer.Interval = 60_000;
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = Math.Max(1, _cfg.UpdateHours) * 3_600_000;
            _ = CheckUpdateAsync(false);
        };
        _updateTimer.Start();
    }

    private async Task CheckHealthAsync(bool laut)
    {
        var gateway = Transcriber.PingAsync(_cfg);
        var llm = _cfg.LlmConfigured ? LlmClient.PingAsync(_cfg.LlmUrl) : Task.FromResult("nicht konfiguriert");
        await Task.WhenAll(gateway, llm).ConfigureAwait(true);

        _healthGateway = Shorten(gateway.Result);
        _healthLlm = Shorten(llm.Result);
        Log.Write("Dienste geprüft. Gateway:", _healthGateway + ".", "LLM:", _healthLlm + ".");

        var whisperWeg = !_healthGateway.StartsWith("Erreichbar");
        var llmWeg = _cfg.LlmConfigured && !_healthLlm.StartsWith("Erreichbar");
        _llmWeg = llmWeg;

        // Antwortet etwas nicht, ist meist nur der Port gewandert. Erst suchen, dann klagen.
        if ((whisperWeg || llmWeg) && _cfg.CanDiscover)
        {
            Log.Write("Dienst nicht erreichbar - starte Suche.");
            if (await SucheUndUebernehmeAsync(laut).ConfigureAwait(true)) return;

            // Die Suche kann etwas eingetragen haben - der alte Befund gilt dann nicht mehr.
            whisperWeg = !_healthGateway.StartsWith("Erreichbar");
            llmWeg = _cfg.LlmConfigured && !_healthLlm.StartsWith("Erreichbar");
            _llmWeg = llmWeg;
        }

        if (whisperWeg) await VersucheAushilfeAsync().ConfigureAwait(true);
        else await BeendeAushilfeAsync().ConfigureAwait(true);

        if (_lokalAushilfe)
        {
            // Kein Grund zur Klage: es laeuft ja, nur eben hier.
            if (laut) Info(WhisperLabel + ": " + WhisperZustand + "\nLLM: " + _healthLlm);
        }
        else if (whisperWeg || llmWeg) Warn(WhisperLabel + ": " + _healthGateway + "\nLLM: " + _healthLlm);
        else if (laut) Info(WhisperLabel + ": " + _healthGateway + "\nLLM: " + _healthLlm);

        static string Shorten(string s) => s.Length <= 90 ? s : s.Substring(0, 87) + "...";
    }

    /// <summary>Kein Dienst da, aber ein Modell liegt hier: dann eben selbst erkennen.
    /// Erst nach bestandener Pruefaufnahme - sonst faende der Benutzer beim naechsten
    /// Diktat heraus, dass die Bibliothek gar nicht zu seinem Rechner passt.</summary>
    private async Task VersucheAushilfeAsync()
    {
        if (_lokalAushilfe) return;
        if (!_cfg.LocalFallback || !_cfg.LocalReady) return;
        if (WhisperModes.Parse(_cfg.EndpointType) == WhisperMode.Local) return;   // laeuft ohnehin hier

        Log.Write("Kein Whisper-Dienst erreichbar - pruefe die Erkennung auf diesem Rechner.");
        var fehler = await LocalWhisper.TestAsync(_cfg).ConfigureAwait(true);
        if (fehler.Length != 0)
        {
            Log.Write("Erkennung auf diesem Rechner nicht einsatzbereit:", fehler);
            Warn("Kein Whisper-Dienst erreichbar, und die Erkennung auf diesem Rechner geht auch nicht:\n" + fehler);
            return;
        }

        _lokalAushilfe = true;
        Log.Write("Diktat l\u00e4uft ab jetzt auf diesem Rechner:", _cfg.LocalModel, "\u00fcber", LocalWhisper.Backend + ".");
        Info("Kein Whisper-Dienst erreichbar.\nDas Diktat l\u00e4uft jetzt auf diesem Rechner - ohne Korrektur.");
        UpdateTooltip();
    }

    /// <summary>Der Dienst antwortet wieder: zurueck ins Netz, und das Modell aus dem
    /// Speicher werfen - ein grosses belegt ueber ein Gigabyte.</summary>
    private async Task BeendeAushilfeAsync()
    {
        if (!_lokalAushilfe) return;

        _lokalAushilfe = false;
        LocalWhisper.Unload();
        Log.Write("Whisper wieder erreichbar - Diktat l\u00e4uft wieder \u00fcber das Netz.");
        Info("Whisper ist wieder erreichbar - das Diktat l\u00e4uft wieder \u00fcber das Netz.");
        UpdateTooltip();
        await Task.CompletedTask;
    }

    /// <summary>Was gerade wirklich erkennt - der Rueckfall zaehlt mehr als die Einstellung.</summary>
    private WhisperMode EffektiverModus =>
        _lokalAushilfe ? WhisperMode.Local : WhisperModes.Parse(_cfg.EndpointType);

    /// <summary>Was in der Whisper-Zeile steht. Bei eingesprungener Aushilfe waere die
    /// Meldung des Dienstes irrefuehrend - erkannt wird ja hier, nicht dort.</summary>
    private string WhisperZustand => _lokalAushilfe
        ? _cfg.LocalModel + " \u00fcber " + LocalWhisper.Backend + " (Dienst nicht erreichbar)"
        : _healthGateway;

    /// <summary>Wie die Whisper-Zeile im Menue heisst - je nach Betriebsart.</summary>
    private string WhisperLabel => EffektiverModus switch
    {
        WhisperMode.Local => "Erkennung hier",
        WhisperMode.Gateway => "Gateway",
        _ => "Whisper",
    };

    /// <summary>Sucht die Dienste. Eingetragen wird nur, was eindeutig ist: Was laeuft,
    /// bleibt unangetastet, und bei mehreren Fundstuecken entscheidet der Mensch ueber
    /// das Menue. Liefert true, wenn danach wieder alles erreichbar ist.</summary>
    private async Task<bool> SucheUndUebernehmeAsync(bool laut)
    {
        if (_searchRunning) return false;
        _searchRunning = true;
        try
        {
            _funde = await ServiceFinder.ScanAsync(_cfg).ConfigureAwait(true);

            var whisperLaeuft = _healthGateway.StartsWith("Erreichbar");
            var llmLaeuft = !_cfg.LlmConfigured || _healthLlm.StartsWith("Erreichbar");

            var eingetragen = new List<string>();
            var mehrdeutig = new List<string>();

            // Whisper: Direktbetrieb hat Vorrang, ein Gateway tut es auch.
            if (!whisperLaeuft)
            {
                var w = _funde.Where(f => f.Kind == ServiceKind.WhisperCpp).ToList();
                if (w.Count == 0) w = _funde.Where(f => f.Kind == ServiceKind.Gateway).ToList();
                if (w.Count == 1) { UebernimmWhisper(w[0]); eingetragen.Add(w[0].ToString()); }
                else if (w.Count > 1) mehrdeutig.Add(w.Count + " Whisper-Dienste");
            }

            if (!llmLaeuft)
            {
                var l = _funde.Where(f => f.Kind == ServiceKind.Llm).ToList();
                if (l.Count == 1) { UebernimmLlm(l[0]); eingetragen.Add(l[0].ToString()); }
                else if (l.Count > 1) mehrdeutig.Add(l.Count + " Sprachmodelle");
            }

            if (eingetragen.Count > 0)
            {
                _cfg.Save();
                Log.Write("Suche: eingetragen -", string.Join(" und ", eingetragen) + ".");
                Info("Neu gefunden und eingetragen:\n" + string.Join("\n", eingetragen));
                await AktualisiereZustandAsync().ConfigureAwait(true);
                return _healthGateway.StartsWith("Erreichbar") &&
                       (!_cfg.LlmConfigured || _healthLlm.StartsWith("Erreichbar"));
            }

            if (mehrdeutig.Count > 0)
            {
                // Zwei gleichwertige Dienste: raten waere schlimmer als fragen.
                Log.Write("Suche: mehrdeutig -", string.Join(", ", mehrdeutig) + ", nichts eingetragen.");
                Warn("Gefunden: " + string.Join(" und ", mehrdeutig) + ".\n" +
                     "Bitte im Menue unter \"Gefundene Dienste\" auswaehlen.");
                return false;
            }

            Log.Write("Suche: nichts einzutragen.");
            if (laut)
                Info(_funde.Count == 0
                    ? "Keine Dienste gefunden."
                    : "Gefunden: " + string.Join(", ", _funde) + ".\nAm Eingetragenen aendert das nichts.");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write("Suche gescheitert:", ex.GetBaseException().Message);
            if (laut) Warn("Die Suche ist gescheitert: " + ex.GetBaseException().Message);
            return false;
        }
        finally
        {
            _searchRunning = false;
        }
    }

    private void UebernimmWhisper(ServiceFinder.Fund f)
    {
        _cfg.GatewayUrl = f.Url;
        _cfg.EndpointType = WhisperModes.Key(f.Kind == ServiceKind.WhisperCpp
            ? WhisperMode.WhisperCpp : WhisperMode.Gateway);
    }

    private void UebernimmLlm(ServiceFinder.Fund f)
    {
        _cfg.LlmUrl = f.Url + "/v1";
        // Welches Modell dort laeuft, sagt der Dienst beim Aufruf selbst.
        _cfg.LlmModel = "";
    }

    /// <summary>Von Hand gewaehlter Dienst aus der Fundliste.</summary>
    private async Task UebernimmUndPruefeAsync(ServiceFinder.Fund f)
    {
        if (f.Kind == ServiceKind.Llm) UebernimmLlm(f); else UebernimmWhisper(f);
        _cfg.Save();
        Log.Write("Von Hand eingetragen:", f.ToString() + ".");
        await AktualisiereZustandAsync().ConfigureAwait(true);
        Info(f + "\n" + (f.Kind == ServiceKind.Llm ? "LLM: " + _healthLlm : WhisperLabel + ": " + WhisperZustand));
    }

    private async Task AktualisiereZustandAsync()
    {
        var w = Transcriber.PingAsync(_cfg);
        var l = _cfg.LlmConfigured ? LlmClient.PingAsync(_cfg.LlmUrl) : Task.FromResult("nicht konfiguriert");
        await Task.WhenAll(w, l).ConfigureAwait(true);
        _healthGateway = w.Result;
        _healthLlm = l.Result;
    }

    /// <summary>Modellwechsel im laufenden whisper.cpp, mit Pruefaufnahme als Netz:
    /// antwortet der Dienst danach nicht, wird das alte Modell zurueckgeholt.</summary>
    private async Task SwitchWhisperModelAsync(string pfad)
    {
        if (_rec.IsRecording || _busy)
        {
            Info("Erst die laufende Aufnahme beenden.");
            return;
        }

        var altesModell = string.IsNullOrWhiteSpace(_cfg.WhisperModel) ? null : _cfg.WhisperModel;

        Log.Write("Whisper-Modell wird gewechselt auf", pfad + ".");
        Info("Lade " + Path.GetFileName(pfad) + " ...");

        var fehler = await Transcriber.LoadModelAsync(_cfg.GatewayUrl, pfad).ConfigureAwait(true);
        if (fehler.Length == 0) fehler = await Transcriber.TestAsync(_cfg).ConfigureAwait(true);

        if (fehler.Length == 0)
        {
            _cfg.WhisperModel = pfad;
            _cfg.Save();
            _healthGateway = await ServiceProbe.DescribeAsync(_cfg.GatewayUrl).ConfigureAwait(true);
            Log.Write("Whisper-Modell gewechselt:", Path.GetFileName(pfad) + ".");
            Info("Modell gewechselt: " + Path.GetFileName(pfad));
            return;
        }

        Log.Write("Modellwechsel gescheitert:", fehler);
        if (altesModell == null)
        {
            Warn("Der Wechsel ist gescheitert: " + fehler +
                 "\nWelches Modell vorher lief, ist nicht bekannt - bitte am Server nachsehen.");
            return;
        }

        var zurueck = await Transcriber.LoadModelAsync(_cfg.GatewayUrl, altesModell).ConfigureAwait(true);
        if (zurueck.Length != 0) _cfg.WhisperModel = "";   // Was laeuft, ist nun offen.
        _healthGateway = await ServiceProbe.DescribeAsync(_cfg.GatewayUrl).ConfigureAwait(true);
        Log.Write("Modellwechsel gescheitert, zurueck auf", Path.GetFileName(altesModell),
                  zurueck.Length == 0 ? "- hat geklappt." : "- misslungen: " + zurueck);
        Warn("Der Wechsel ist gescheitert: " + fehler + "\n" +
             (zurueck.Length == 0
                 ? "Das vorherige Modell laeuft wieder."
                 : "Auch das Zurueckholen misslang: " + zurueck));
    }

    private async Task CheckUpdateAsync(bool laut)
    {
        if (_updateRunning) return;
        _updateRunning = true;
        try
        {
            var release = await Updater.CheckAsync(_cfg).ConfigureAwait(true);
            if (release == null)
            {
                if (laut) Info("Es liegt nichts Neueres bereit. Laufende Fassung: " + Updater.CurrentText + ".");
                return;
            }

            if (!laut && string.Equals(release.VersionText, _cfg.UpdateSkip, StringComparison.OrdinalIgnoreCase))
            {
                Log.Write("Update:", release.VersionText, "ist übersprungen.");
                return;
            }

            var datei = await Updater.DownloadAsync(release).ConfigureAwait(true);
            _update = release;
            _updateFile = datei;

            // Eine Sprechblase je Fassung, nicht bei jedem Suchlauf.
            if (_announced != release.VersionText)
            {
                _announced = release.VersionText;
                Info("Version " + release.VersionText + " liegt bereit." +
                     (release.Notes.Length > 0 ? "\n" + FirstLine(release.Notes) : "") +
                     "\nIm Tray-Menü installieren.");
            }
        }
        catch (Exception ex)
        {
            Log.Write("Update fehlgeschlagen:", ex.GetBaseException().Message);
            if (laut) Warn("Update fehlgeschlagen: " + ex.GetBaseException().Message);
        }
        finally { _updateRunning = false; }
    }

    private void InstallUpdate()
    {
        if (_update == null || _updateFile == null) return;
        if (_rec.IsRecording || _busy)
        {
            Warn("Gerade läuft eine Aufnahme. Bitte gleich noch einmal.");
            return;
        }
        try
        {
            Log.Write("Update: installiere", _update.VersionText, "- das Setup startet das Programm neu.");
            Updater.StartInstaller(_updateFile);
        }
        catch (Exception ex)
        {
            Log.Write("Update: Setup ließ sich nicht starten:", ex.GetBaseException().Message);
            Warn("Setup ließ sich nicht starten: " + ex.GetBaseException().Message);
        }
    }

    private void SkipUpdate()
    {
        if (_update == null) return;
        _cfg.UpdateSkip = _update.VersionText;
        _cfg.Save();
        Log.Write("Update:", _update.VersionText, "wird nicht mehr angeboten.");
        _update = null;
        _updateFile = null;
    }

    private static string FirstLine(string s)
    {
        var i = s.IndexOf('\n');
        var z = (i < 0 ? s : s.Substring(0, i)).Trim();
        return z.Length <= 120 ? z : z.Substring(0, 117) + "...";
    }

    private void Info(string msg)
    {
        try { _icon.ShowBalloonTip(8000, "Voice Push-to-Talk", msg, ToolTipIcon.Info); } catch { }
    }

    /// <summary>Setup und Deinstallation können die laufende Instanz so sauber beenden.</summary>
    private void RegisterQuitSignal()
    {
        try
        {
            _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.QuitEventName);
            _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitEvent, (_, _) =>
            {
                try { _sync.BeginInvoke(new Action(() => { Log.Write("Beendet auf Signal."); ExitThread(); })); }
                catch (Exception ex) { Log.Write("Quit-Signal:", ex.Message); }
            }, null, Timeout.Infinite, true);
        }
        catch (Exception ex) { Log.Write("Quit-Signal nicht verfügbar:", ex.Message); }
    }

    private static Icon LoadIcon()
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("VoicePTT.voiceptt.ico");
            if (s != null) return new Icon(s, SystemInformation.SmallIconSize);
        }
        catch (Exception ex) { Log.Write("Symbol laden fehlgeschlagen:", ex.Message); }
        return SystemIcons.Application;
    }

    // ---------------- Push-to-Talk ----------------

    private void OnPressed(Profile profile)
    {
        if (_rec.IsRecording) return;
        try
        {
            _rec.Start(_cfg);
            _running = profile;
            Beep(profile.BeepHz, 55);
            UpdateTooltip();
        }
        catch (Exception ex)
        {
            Log.Write("Start fehlgeschlagen:", ex.Message);
            Beep(300, 200);
            Warn("Aufnahme nicht möglich: " + ex.Message);
        }
    }

    private async void OnReleased(Profile profile)
    {
        if (!_rec.IsRecording) return;
        Beep(520, 55);
        _running = null;
        UpdateTooltip();

        byte[] wav;
        try
        {
            wav = await _rec.StopAsync();
        }
        catch (Exception ex)
        {
            Log.Write("Stop fehlgeschlagen:", ex.Message);
            Beep(300, 200);
            return;
        }

        var seconds = Wav.Seconds(wav, _cfg.SampleRate);
        if (seconds < _cfg.MinSeconds)
        {
            Log.Write(profile.ToString(), "- zu kurz (" + seconds.ToString("0.00") + " s), verworfen.");
            Beep(300, 150);
            return;
        }

        _busy = true;
        UpdateTooltip();
        var watch = Stopwatch.StartNew();
        try
        {
            // Korrigiert der Client selbst, holt er beim Gateway bewusst den Rohtext.
            // Ohne konfiguriertes LLM übernimmt das Gateway die Korrektur wie bisher.
            var llm = profile.UsesLlm && _cfg.LlmConfigured;
            var gatewayCorrection = profile.UsesGatewayCorrection || (profile.UsesLlm && !_cfg.LlmConfigured);

            // Unterwegs ist meist auch das Sprachmodell weg. Es trotzdem zu fragen hiesse,
            // vor jedem eingefuegten Satz auf einen Zeitablauf zu warten.
            if (llm && _lokalAushilfe && _llmWeg)
            {
                llm = false;
                Log.Write(profile.ToString(), "- kein Sprachmodell erreichbar, Text bleibt roh.");
            }

            var text = await Transcriber.TranscribeAsync(wav, _cfg, gatewayCorrection, EffektiverModus);
            var whisperMs = watch.ElapsedMilliseconds;
            if (string.IsNullOrWhiteSpace(text))
            {
                Log.Write(profile.ToString(), "- leeres Ergebnis nach", whisperMs + " ms");
                Beep(300, 150);
                return;
            }

            long llmMs = 0;
            if (llm)
            {
                var t0 = watch.ElapsedMilliseconds;
                try
                {
                    text = await LlmClient.ProcessAsync(text, profile, _cfg);
                }
                catch (Exception ex)
                {
                    var msg = ex.GetBaseException().Message;
                    Log.Write(profile.ToString(), "- Nachbearbeitung fehlgeschlagen:", msg);
                    Warn("Nachbearbeitung fehlgeschlagen, Rohtext eingefügt: " + msg);
                }
                llmMs = watch.ElapsedMilliseconds - t0;
            }

            if (profile.Replacements) text = Vocabulary.ApplyReplacements(text, _cfg);

            if (string.IsNullOrWhiteSpace(text))
            {
                Beep(300, 150);
                return;
            }

            Log.Write(profile.ToString(), "- Audio " + seconds.ToString("0.0") + " s,",
                      "Whisper " + whisperMs + " ms,",
                      llm ? "LLM " + llmMs + " ms," : "ohne LLM,",
                      "eingefügt:", Quote(text));
            TextInserter.Insert(text, _cfg, profile);
            Beep(780, 55);
        }
        catch (Exception ex)
        {
            var msg = ex.GetBaseException().Message;
            Log.Write(profile.ToString(), "- Fehler:", msg);
            Beep(300, 250);
            Warn("Transkription fehlgeschlagen: " + msg);
        }
        finally
        {
            _busy = false;
            UpdateTooltip();
        }
    }

    private static string Quote(string t) => "\"" + (t.Length <= 80 ? t : t.Substring(0, 80) + "...") + "\"";

    private void Beep(double f, int ms) => Tone.Play(f, ms, _cfg.Beep ? _cfg.BeepVolume : 0);

    private void Warn(string msg)
    {
        try { _icon.ShowBalloonTip(5000, "Voice Push-to-Talk", msg, ToolTipIcon.Warning); } catch { }
    }

    private void UpdateTooltip()
    {
        string state;
        if (_modellLaedt) state = "Modell wird geladen: " + _modellProzent + " %";
        else if (_running != null) state = "Aufnahme: " + _running.Name;
        else if (_busy) state = "Wird verarbeitet...";
        else if (_lokalAushilfe) state = "Erkennung auf diesem Rechner";
        else
        {
            var first = _cfg.Profiles.FirstOrDefault(p => p.Active);
            state = first == null ? "keine Taste aktiv" : HotkeyNames.Display(first.Hotkey) + " halten zum Sprechen";
        }

        var text = "Voice Push-to-Talk - " + state;
        _icon.Text = text.Length > 63 ? text.Substring(0, 60) + "..." : text;
    }

    // ---------------- Menü ----------------

    private void BuildMenu()
    {
        _menu.Items.Clear();

        _menu.Items.Add(new ToolStripMenuItem("Voice Push-to-Talk " + Updater.CurrentText) { Enabled = false });
        _menu.Items.Add(new ToolStripMenuItem(WhisperLabel + ": " + WhisperZustand) { Enabled = false });
        _menu.Items.Add(new ToolStripMenuItem("LLM: " + _healthLlm) { Enabled = false });
        _menu.Items.Add(new ToolStripSeparator());

        if (_update != null && _updateFile != null)
        {
            var upd = new ToolStripMenuItem("Version " + _update.VersionText + " installieren", null,
                                            (_, _) => InstallUpdate());
            upd.Font = new Font(upd.Font, FontStyle.Bold);
            if (_update.Notes.Length > 0) upd.ToolTipText = _update.Notes;
            _menu.Items.Add(upd);
            _menu.Items.Add(new ToolStripMenuItem("Version " + _update.VersionText + " überspringen", null,
                                                  (_, _) => SkipUpdate()));
            _menu.Items.Add(new ToolStripSeparator());
        }

        var any = false;
        foreach (var p in _cfg.Profiles.Where(p => p.Active))
        {
            var hint = p.UsesLlm ? (_cfg.LlmConfigured ? p.Correction : "ohne LLM-Adresse: Gateway") : p.Correction;
            _menu.Items.Add(new ToolStripMenuItem(p + "   (" + hint + ")") { Enabled = false });
            any = true;
        }
        if (!any) _menu.Items.Add(new ToolStripMenuItem("Kein Profil aktiv") { Enabled = false });
        _menu.Items.Add(new ToolStripSeparator());

        var web = new ToolStripMenuItem("Weboberfläche öffnen", null, (_, _) => OpenWebUi());
        web.Font = new Font(web.Font, FontStyle.Bold);
        _menu.Items.Add(web);

        _menu.Items.Add(MicMenu());
        _menu.Items.Add(VolumeMenu());
        if (_cfg.WhisperModels.Count > 0 &&
            WhisperModes.Parse(_cfg.EndpointType) == WhisperMode.WhisperCpp)
            _menu.Items.Add(WhisperModelMenu());
        _menu.Items.Add(LocalMenu());

        var passthrough = new ToolStripMenuItem("Taste an aktives Fenster weitergeben", null, (_, _) =>
        {
            _cfg.SuppressHotkey = !_cfg.SuppressHotkey;
            _hook.Suppress = _cfg.SuppressHotkey;
            _cfg.Save();
        })
        { Checked = !_cfg.SuppressHotkey };
        _menu.Items.Add(passthrough);

        var auto = new ToolStripMenuItem("Automatisch mit Windows starten", null, (_, _) =>
            Autostart.Set(!Autostart.IsEnabled()))
        { Checked = Autostart.IsEnabled() };
        _menu.Items.Add(auto);

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Einstellungen...", null, (_, _) => ShowSettings()));
        _menu.Items.Add(new ToolStripMenuItem("Konfigurationsdatei öffnen", null,
            (_, _) => Paths.OpenInShell(Paths.ConfigPath)));
        _menu.Items.Add(new ToolStripMenuItem("Protokoll öffnen", null, (_, _) =>
        {
            if (!File.Exists(Paths.LogPath)) Log.Write("Protokoll geöffnet.");
            Paths.OpenInShell(Paths.LogPath);
        }));
        _menu.Items.Add(new ToolStripMenuItem("Dienste prüfen", null, (_, _) => _ = CheckHealthAsync(true)));
        if (_cfg.CanDiscover)
            _menu.Items.Add(new ToolStripMenuItem("Dienste suchen", null,
                (_, _) => _ = SucheUndUebernehmeAsync(true)) { Enabled = !_searchRunning });
        if (_funde.Count > 0) _menu.Items.Add(FundMenu());
        if (_cfg.UpdateEnabled)
            _menu.Items.Add(new ToolStripMenuItem("Nach Updates suchen", null, (_, _) => _ = CheckUpdateAsync(true)));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Beenden", null, (_, _) => ExitApp()));
    }

    private ToolStripMenuItem FundMenu()
    {
        var root = new ToolStripMenuItem("Gefundene Dienste");
        foreach (var f in _funde)
        {
            var fund = f;
            var schon = fund.Kind == ServiceKind.Llm
                ? string.Equals(fund.Url + "/v1", (_cfg.LlmUrl ?? "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                : string.Equals(fund.Url, (_cfg.GatewayUrl ?? "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            root.DropDownItems.Add(new ToolStripMenuItem(fund.ToString(), null,
                (_, _) => _ = UebernimmUndPruefeAsync(fund)) { Checked = schon });
        }
        return root;
    }

    private ToolStripMenuItem WhisperModelMenu()
    {
        var root = new ToolStripMenuItem("Whisper-Modell");
        foreach (var pfad in _cfg.WhisperModels)
        {
            var name = Path.GetFileName(pfad);
            var p = pfad;
            root.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => _ = SwitchWhisperModelAsync(p))
            {
                // whisper.cpp wird nicht gefragt - es antwortet darauf nicht.
                Checked = string.Equals(pfad, _cfg.WhisperModel, StringComparison.OrdinalIgnoreCase),
            });
        }
        return root;
    }

    /// <summary>Alles zur Erkennung auf diesem Rechner: Modell holen, auswaehlen,
    /// von Hand umschalten. Nur hier, nicht im Einstellungsdialog - es geht um
    /// Dateien von einigen hundert Megabyte, das will sichtbar sein.</summary>
    private ToolStripMenuItem LocalMenu()
    {
        var root = new ToolStripMenuItem("Erkennung hier (ohne Netz)");

        var da = LocalWhisper.Installed();
        root.DropDownItems.Add(new ToolStripMenuItem(
            _cfg.LocalReady
                ? "Bereit: " + _cfg.LocalModel + (LocalWhisper.Ready ? " \u00fcber " + LocalWhisper.Backend : "")
                : "Kein Modell vorhanden") { Enabled = false });
        root.DropDownItems.Add(new ToolStripSeparator());

        // Vorhandene Modelle zur Auswahl
        foreach (var datei in da)
        {
            var d = datei;
            var k = ModelStore.Find(d);
            root.DropDownItems.Add(new ToolStripMenuItem(k?.Label ?? d, null, (_, _) => WaehleLokalesModell(d))
            {
                Checked = string.Equals(d, _cfg.LocalModel, StringComparison.OrdinalIgnoreCase),
            });
        }
        if (da.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());

        // Was noch fehlt, laesst sich holen
        var fehlend = ModelStore.Catalog.Where(m => !da.Contains(m.File, StringComparer.OrdinalIgnoreCase)).ToList();
        if (fehlend.Count > 0)
        {
            var holen = new ToolStripMenuItem("Modell holen") { Enabled = !_modellLaedt };
            foreach (var m in fehlend)
            {
                var mm = m;
                holen.DropDownItems.Add(new ToolStripMenuItem(
                    m.Label + "   (" + m.SizeText + ")", null, (_, _) => _ = HoleModellAsync(mm))
                { ToolTipText = m.Hint });
            }
            root.DropDownItems.Add(holen);
        }

        if (da.Count > 0)
        {
            var weg = new ToolStripMenuItem("Modell l\u00f6schen");
            foreach (var datei in da)
            {
                var d = datei;
                weg.DropDownItems.Add(new ToolStripMenuItem(ModelStore.Find(d)?.Label ?? d, null,
                    (_, _) => LoescheLokalesModell(d)));
            }
            root.DropDownItems.Add(weg);
        }

        // Von Hand umschalten - zum Ausprobieren, ohne das Netz abzuziehen
        if (_cfg.LocalReady && WhisperModes.Parse(_cfg.EndpointType) != WhisperMode.Local)
        {
            root.DropDownItems.Add(new ToolStripSeparator());
            root.DropDownItems.Add(_lokalAushilfe
                ? new ToolStripMenuItem("Wieder \u00fcber das Netz erkennen", null,
                                        (_, _) => _ = BeendeAushilfeAsync())
                : new ToolStripMenuItem("Jetzt hier erkennen (zum Ausprobieren)", null,
                                        (_, _) => _ = ErzwingeAushilfeAsync()));
        }

        return root;
    }

    private void WaehleLokalesModell(string datei)
    {
        _cfg.LocalModel = datei;
        _cfg.Save();
        LocalWhisper.Unload();        // beim naechsten Diktat wird das neue geladen
        Log.Write("Modell f\u00fcr diesen Rechner gew\u00e4hlt:", datei + ".");
        Info("Modell gew\u00e4hlt: " + (ModelStore.Find(datei)?.Label ?? datei));
    }

    private void LoescheLokalesModell(string datei)
    {
        if (MessageBox.Show(ModelStore.Find(datei)?.Label + " (" + datei + ") wirklich l\u00f6schen?\n" +
                            "Zum Wiederholen muss es neu geladen werden.",
                            "Modell l\u00f6schen", MessageBoxButtons.YesNo, MessageBoxIcon.Question)
            != DialogResult.Yes) return;

        if (string.Equals(datei, _cfg.LocalModel, StringComparison.OrdinalIgnoreCase)) LocalWhisper.Unload();

        var fehler = ModelStore.Remove(datei);
        if (fehler.Length != 0) { Warn("L\u00f6schen gescheitert: " + fehler); return; }

        if (string.Equals(datei, _cfg.LocalModel, StringComparison.OrdinalIgnoreCase))
        {
            // Ein anderes vorhandenes nachruecken lassen, sonst steht der Rueckfall leer da.
            _cfg.LocalModel = LocalWhisper.Installed().FirstOrDefault() ?? "";
            _cfg.Save();
            if (_lokalAushilfe && !_cfg.LocalReady) _lokalAushilfe = false;
        }
        Log.Write("Modell gel\u00f6scht:", datei + ".");
        Info("Gel\u00f6scht: " + datei);
    }

    /// <summary>Von Hand auf diesen Rechner umschalten, um es einmal zu sehen -
    /// die naechste Dienstpruefung holt es wieder zurueck, sobald Whisper antwortet.</summary>
    private async Task ErzwingeAushilfeAsync()
    {
        if (_rec.IsRecording || _busy) { Info("Erst die laufende Aufnahme beenden."); return; }

        var fehler = await LocalWhisper.TestAsync(_cfg).ConfigureAwait(true);
        if (fehler.Length != 0) { Warn("Die Erkennung auf diesem Rechner geht nicht:\n" + fehler); return; }

        _lokalAushilfe = true;
        UpdateTooltip();
        Log.Write("Von Hand auf diesen Rechner umgestellt:", _cfg.LocalModel, "\u00fcber", LocalWhisper.Backend + ".");
        Info("Diktat l\u00e4uft jetzt auf diesem Rechner: " + LocalWhisper.Backend +
             "\nDie n\u00e4chste Dienstpr\u00fcfung schaltet zur\u00fcck, sobald Whisper wieder antwortet.");
    }

    private async Task HoleModellAsync(ModelInfo m)
    {
        if (_modellLaedt) { Info("Es wird schon ein Modell geladen."); return; }

        _modellLaedt = true;
        _modellProzent = 0;
        UpdateTooltip();
        Log.Write("Modell wird geholt:", m.File, "(" + m.SizeText + ")");
        Info("Lade " + m.Label + " (" + m.SizeText + ").\nDer Fortschritt steht im Hinweistext des Symbols.");

        var fortschritt = new Progress<int>(prozent =>
        {
            _modellProzent = prozent;
            UpdateTooltip();
        });

        var fehler = await ModelStore.FetchAsync(m, fortschritt).ConfigureAwait(true);

        _modellLaedt = false;
        UpdateTooltip();

        if (fehler.Length != 0)
        {
            Log.Write("Modell konnte nicht geholt werden:", fehler);
            Warn("Das Modell konnte nicht geladen werden:\n" + fehler);
            return;
        }

        // Noch keins eingestellt? Dann dieses - sonst haette das Holen keine Wirkung.
        if (string.IsNullOrWhiteSpace(_cfg.LocalModel))
        {
            _cfg.LocalModel = m.File;
            _cfg.Save();
        }
        Info(m.Label + " ist da.\nDas Diktat l\u00e4uft jetzt auch ohne Heimnetz.");
    }

    private ToolStripMenuItem MicMenu()
    {
        var root = new ToolStripMenuItem("Mikrofon");
        root.DropDownItems.Add(new ToolStripMenuItem("Standard (automatisch)", null, (_, _) => SetMic(null))
        { Checked = string.IsNullOrWhiteSpace(_cfg.InputDevice) });

        var devices = Recorder.Devices();
        if (devices.Count > 0) root.DropDownItems.Add(new ToolStripSeparator());
        foreach (var (_, name) in devices)
        {
            var n = name;
            root.DropDownItems.Add(new ToolStripMenuItem(n, null, (_, _) => SetMic(n))
            { Checked = string.Equals(_cfg.InputDevice, n, StringComparison.OrdinalIgnoreCase) });
        }
        if (devices.Count == 0)
            root.DropDownItems.Add(new ToolStripMenuItem("Kein Mikrofon gefunden") { Enabled = false });
        return root;
    }

    private void SetMic(string name)
    {
        _cfg.InputDevice = name;
        _cfg.Save();
        Log.Write("Mikrofon gewählt:", name ?? "Standard");
    }

    private ToolStripMenuItem VolumeMenu()
    {
        var root = new ToolStripMenuItem("Ton-Lautstärke");
        (string Label, double Value)[] levels =
        {
            ("Aus", 0.0), ("Sehr leise", 0.03), ("Leise", 0.08),
            ("Mittel", 0.2), ("Lauter", 0.5), ("Voll", 1.0),
        };
        foreach (var (label, value) in levels)
        {
            var v = value;
            root.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) =>
            {
                _cfg.BeepVolume = v;
                _cfg.Beep = v > 0;
                _cfg.Save();
                Tone.Play(700, 60, v);
            })
            { Checked = Math.Abs((_cfg.Beep ? _cfg.BeepVolume : 0) - v) < 0.001 });
        }
        return root;
    }

    private void OpenWebUi()
    {
        var url = (_cfg.GatewayUrl ?? "").Trim();
        if (url.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Write("Weboberfläche öffnen fehlgeschlagen:", ex.Message); }
    }

    private void ShowSettings()
    {
        using var f = new SettingsForm(_cfg);
        if (f.ShowDialog() != DialogResult.OK) return;
        _cfg.Sanitized().Save();
        _hook.Suppress = _cfg.SuppressHotkey;
        _hook.SetProfiles(_cfg.Profiles);
        UpdateTooltip();
        Log.Write("Einstellungen gespeichert.");
    }

    private void ExitApp()
    {
        Log.Write("Beendet über Tray-Menü.");
        ExitThread();
    }

    protected override void ExitThreadCore()
    {
        try { _icon.Visible = false; } catch { }
        _updateTimer.Stop();
        _updateTimer.Dispose();
        _quitWait?.Unregister(null);
        _quitEvent?.Dispose();
        _hook.Dispose();
        _rec.Dispose();
        _icon.Dispose();
        _menu.Dispose();
        _sync.Dispose();
        base.ExitThreadCore();
    }
}
