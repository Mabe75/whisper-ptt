using System.Diagnostics;
using System.Text;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace VoicePTT;

/// <summary>Spracherkennung auf diesem Rechner - der Rueckfall, wenn das Heimnetz
/// fehlt. Das Sprachmodell bleibt dabei aussen vor: unterwegs kommt der Rohtext,
/// korrigiert wird wieder zu Hause. Besser roh als gar nichts.</summary>
public static class LocalWhisper
{
    // whisper.cpp ist nicht fuer gleichzeitige Aufrufe gebaut, und die Fabrik erst recht
    // nicht. Diktate kommen ohnehin nacheinander - das Tor stellt es sicher.
    private static readonly SemaphoreSlim Tor = new(1, 1);

    private static WhisperFactory _factory;
    private static string _geladen = "";
    private static bool _reihenfolgeGesetzt;

    /// <summary>Welche Bibliothek wirklich genommen wurde. Steht erst fest, wenn
    /// zum ersten Mal ein Modell geladen wurde - vorher waere es geraten.</summary>
    public static string Backend => RuntimeOptions.LoadedLibrary switch
    {
        RuntimeLibrary.Vulkan => "Grafikkarte (Vulkan)",
        RuntimeLibrary.Cuda or RuntimeLibrary.Cuda12 => "Grafikkarte (CUDA)",
        RuntimeLibrary.Cpu => "Prozessor",
        RuntimeLibrary.CpuNoAvx => "Prozessor (ohne AVX)",
        null => "noch nicht geladen",
        _ => RuntimeOptions.LoadedLibrary.ToString(),
    };

    public static bool Ready => _factory != null;
    public static string LoadedModel => _geladen;

    public static string PathOf(string datei) =>
        Path.Combine(Paths.ModelDir, datei ?? "");

    /// <summary>Alle Modelle, die hier liegen - unabhaengig davon, was eingestellt ist.</summary>
    public static List<string> Installed()
    {
        try
        {
            return Directory.Exists(Paths.ModelDir)
                ? Directory.GetFiles(Paths.ModelDir, "*.bin").Select(Path.GetFileName).OrderBy(n => n).ToList()
                : new List<string>();
        }
        catch (Exception ex)
        {
            Log.Write("Modellordner nicht lesbar:", ex.GetBaseException().Message);
            return new List<string>();
        }
    }

    public static async Task<string> TranscribeAsync(byte[] wav, AppConfig cfg, CancellationToken ct = default)
    {
        if (!cfg.LocalReady)
            throw new InvalidOperationException(
                "Auf diesem Rechner liegt kein Modell. Im Menue unter \"Erkennung hier\" laesst sich eines holen.");

        await Tor.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StelleFactory(cfg);

            // Ohne Sprachangabe nimmt whisper.cpp Englisch an - ein deutsches Diktat
            // kaeme uebersetzt zurueck. Genau wie im Direktbetrieb also "auto".
            var sprache = (cfg.Language ?? "").Trim();
            if (sprache.Length == 0) sprache = "auto";

            var builder = _factory.CreateBuilder().WithLanguage(sprache);
            if (cfg.LocalThreads > 0) builder = builder.WithThreads(cfg.LocalThreads);

            if (cfg.SendVocabularyToWhisper)
            {
                var hint = Vocabulary.WhisperPrompt(cfg);
                if (!string.IsNullOrWhiteSpace(hint)) builder = builder.WithPrompt(hint);
            }

            using var processor = builder.Build();
            using var ms = new MemoryStream(wav, false);

            var sb = new StringBuilder();
            await foreach (var seg in processor.ProcessAsync(ms, ct).ConfigureAwait(false))
                sb.Append(seg.Text);

            // Abschnitte kommen einzeln; ein Umbruch mitten im Diktat wuerde die
            // Eingabemaske abschicken. Dieselbe Regel wie beim Dienst im Netz.
            return Transcriber.OneLine(sb.ToString());
        }
        finally
        {
            Tor.Release();
        }
    }

    /// <summary>Eine Sekunde Stille durchschicken: danach ist sicher, dass das Modell
    /// wirklich laedt und die Bibliothek zum Rechner passt. Leer bei Erfolg.</summary>
    public static async Task<string> TestAsync(AppConfig cfg, CancellationToken ct = default)
    {
        try
        {
            await TranscribeAsync(Wav.Silence(TimeSpan.FromSeconds(1)), cfg, ct).ConfigureAwait(false);
            return "";
        }
        catch (Exception ex)
        {
            return ex.GetBaseException().Message;
        }
    }

    /// <summary>Modell aus dem Speicher werfen - ein grosses belegt ueber ein Gigabyte.</summary>
    public static void Unload()
    {
        Tor.Wait();
        try
        {
            _factory?.Dispose();
            _factory = null;
            _geladen = "";
        }
        finally
        {
            Tor.Release();
        }
    }

    private static void StelleFactory(AppConfig cfg)
    {
        if (_factory != null && _geladen == cfg.LocalModel) return;

        SetzeReihenfolge(cfg);
        _factory?.Dispose();
        _factory = null;
        _geladen = "";

        var uhr = Stopwatch.StartNew();
        _factory = WhisperFactory.FromPath(PathOf(cfg.LocalModel));
        uhr.Stop();
        _geladen = cfg.LocalModel;

        Log.Write("Erkennung auf diesem Rechner bereit:", cfg.LocalModel, "ueber", Backend,
                  "(" + uhr.Elapsed.TotalSeconds.ToString("0.0") + " s zum Laden)");
    }

    /// <summary>Die Bibliothek wird je Programmlauf nur einmal geladen; eine spaeter
    /// geaenderte Einstellung greift erst nach einem Neustart. Darum nur einmal setzen.</summary>
    private static void SetzeReihenfolge(AppConfig cfg)
    {
        if (_reihenfolgeGesetzt) return;

        RuntimeOptions.RuntimeLibraryOrder = (cfg.LocalBackend ?? "auto") switch
        {
            "cpu" => new List<RuntimeLibrary> { RuntimeLibrary.Cpu },
            "vulkan" => new List<RuntimeLibrary> { RuntimeLibrary.Vulkan },
            // Vulkan zuerst, der Prozessor als Netz darunter. CUDA ist bewusst nicht
            // dabei: Vulkan bedient AMD, Intel und NVIDIA, CUDA nur NVIDIA.
            _ => new List<RuntimeLibrary> { RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu },
        };
        _reihenfolgeGesetzt = true;
    }
}
