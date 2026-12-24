using System.Net.Http;

namespace VoicePTT;

/// <summary>Ein Modell, das sich fuer die Erkennung auf diesem Rechner holen laesst.</summary>
public sealed record ModelInfo(string File, string Label, long Bytes, string Hint)
{
    public string SizeText => (Bytes / 1048576.0).ToString("0") + " MB";
}

/// <summary>Holt Spracherkennungsmodelle nach %LOCALAPPDATA%\VoicePTT\models.
/// Sie liegen bewusst nicht im Installer: er bliebe sonst nicht bei 50 MB, und wer
/// das Heimnetz nie verlaesst, braucht sie gar nicht.</summary>
public static class ModelStore
{
    public const string BaseUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    /// <summary>Gemessen an 32 s deutscher Sprache: das grosse Modell erkennt Wort fuer
    /// Wort dasselbe wie das volle 1,5-GB-Modell auf dem Heimserver, braucht dafuer aber
    /// eine Grafikkarte (1,2 s statt 24 s). Das kleine ist auch auf dem Prozessor flott.</summary>
    public static readonly ModelInfo[] Catalog =
    {
        new("ggml-large-v3-turbo-q5_0.bin", "Gross - wie zu Hause",
            574041195L, "beste Erkennung, auf dem Prozessor allein aber zaeh"),
        new("ggml-small-q5_1.bin", "Klein - fuer den Prozessor",
            190085487L, "merklich schwaecher, laeuft dafuer ueberall fluessig"),
        new("ggml-base-q5_1.bin", "Sehr klein - Notbehelf",
            59700000L, "nur wenn Platz oder Leitung knapp sind"),
    };

    public static ModelInfo Find(string datei) =>
        Catalog.FirstOrDefault(m => string.Equals(m.File, datei, StringComparison.OrdinalIgnoreCase));

    /// <summary>Welches Modell passt zu diesem Rechner? Ohne brauchbare Grafikkarte
    /// waere das grosse eine Geduldsprobe.</summary>
    public static ModelInfo Suggested(bool mitGrafikkarte) =>
        mitGrafikkarte ? Catalog[0] : Catalog[1];

    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,   // je Lesevorgang begrenzt, nicht insgesamt
    };

    /// <summary>Laedt das Modell herunter. Meldet den Fortschritt in Prozent.
    /// Liefert leer bei Erfolg, sonst den Grund.</summary>
    public static async Task<string> FetchAsync(ModelInfo m, IProgress<int> fortschritt,
                                                CancellationToken ct = default)
    {
        var ziel = LocalWhisper.PathOf(m.File);
        var teil = ziel + ".teil";

        try
        {
            Directory.CreateDirectory(Paths.ModelDir);

            using var resp = await Http.GetAsync(BaseUrl + m.File, HttpCompletionOption.ResponseHeadersRead, ct)
                                       .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return "HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase;

            var gesamt = resp.Content.Headers.ContentLength ?? 0;

            await using (var quelle = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var datei = new FileStream(teil, FileMode.Create, FileAccess.Write, FileShare.None,
                                                    1 << 20, useAsync: true))
            {
                var puffer = new byte[1 << 20];
                long bisher = 0;
                var zuletzt = -1;
                int n;
                while ((n = await quelle.ReadAsync(puffer, ct).ConfigureAwait(false)) > 0)
                {
                    await datei.WriteAsync(puffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    bisher += n;
                    if (gesamt > 0)
                    {
                        var p = (int)(bisher * 100 / gesamt);
                        if (p != zuletzt) { zuletzt = p; fortschritt?.Report(p); }
                    }
                }
            }

            // Ein abgebrochener Download hinterlaesst sonst eine Datei, die beim Laden
            // erst viel spaeter als unbrauchbar auffaellt.
            var da = new FileInfo(teil).Length;
            if (gesamt > 0 && da != gesamt)
            {
                try { File.Delete(teil); } catch { }
                return "unvollstaendig geladen (" + da + " von " + gesamt + " Bytes)";
            }

            File.Move(teil, ziel, true);
            Log.Write("Modell geladen:", m.File, "(" + (da / 1048576) + " MB)");
            return "";
        }
        catch (Exception ex)
        {
            try { if (File.Exists(teil)) File.Delete(teil); } catch { }
            return ex.GetBaseException().Message;
        }
    }

    /// <summary>Loescht ein geholtes Modell wieder.</summary>
    public static string Remove(string datei)
    {
        try
        {
            var p = LocalWhisper.PathOf(datei);
            if (File.Exists(p)) File.Delete(p);
            return "";
        }
        catch (Exception ex)
        {
            return ex.GetBaseException().Message;
        }
    }
}
