using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoicePTT;

/// <summary>Welcher Dienst nimmt die Aufnahme entgegen.</summary>
public enum WhisperMode
{
    /// <summary>Eigenes Gateway: POST /api/transcribe, korrigiert auf Wunsch selbst.</summary>
    Gateway,

    /// <summary>OpenAI-kompatibel: POST /v1/audio/transcriptions.</summary>
    OpenAi,

    /// <summary>whisper.cpp im Servermodus: POST /inference. Kennt die OpenAI-Route nicht.</summary>
    WhisperCpp,

    /// <summary>Auf diesem Rechner, ohne Netz. Fuer unterwegs; korrigiert wird nicht.</summary>
    Local,
}

public static class WhisperModes
{
    public const string Gateway = "gateway";
    public const string OpenAi = "openai";
    public const string WhisperCpp = "whispercpp";
    public const string Local = "local";

    public static WhisperMode Parse(string s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        OpenAi => WhisperMode.OpenAi,
        WhisperCpp or "whisper.cpp" or "inference" => WhisperMode.WhisperCpp,
        Local or "lokal" or "offline" => WhisperMode.Local,
        _ => WhisperMode.Gateway,
    };

    public static string Key(WhisperMode m) => m switch
    {
        WhisperMode.OpenAi => OpenAi,
        WhisperMode.WhisperCpp => WhisperCpp,
        WhisperMode.Local => Local,
        _ => Gateway,
    };

    public static string Label(WhisperMode m) => m switch
    {
        WhisperMode.OpenAi => "openai (OpenAI-kompatibler Whisper-Server)",
        WhisperMode.WhisperCpp => "whisper.cpp (direkt, ohne Gateway)",
        WhisperMode.Local => "local (auf diesem Rechner, ohne Netz)",
        _ => "gateway (eigener Dienst)",
    };
}

/// <summary>Schickt die Aufnahme an das Gateway, an einen OpenAI-kompatiblen
/// Whisper-Server oder direkt an whisper.cpp.</summary>
public static class Transcriber
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(120)
    };

    /// <param name="gatewayCorrection">Soll das Gateway selbst korrigieren? Übernimmt der Client
    /// die Nachbearbeitung, wird hier false gesetzt und der Rohtext angefordert.</param>
    /// <param name="erzwungen">Setzt den eingestellten Modus ausser Kraft - damit der
    /// Rueckfall auf diesen Rechner greifen kann, ohne die Konfiguration umzuschreiben:
    /// die soll den Heimweg behalten.</param>
    public static async Task<string> TranscribeAsync(byte[] wav, AppConfig cfg, bool gatewayCorrection,
                                                     WhisperMode? erzwungen = null,
                                                     CancellationToken ct = default)
    {
        var mode = erzwungen ?? WhisperModes.Parse(cfg.EndpointType);

        // Auf diesem Rechner laeuft nichts ueber HTTP.
        if (mode == WhisperMode.Local)
            return await LocalWhisper.TranscribeAsync(wav, cfg, ct).ConfigureAwait(false);

        var url = BuildUrl(cfg);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        // Bewusst von Hand gesetzt: die Kurzform ohne filename*-Zusatz, genau wie beim alten Client.
        file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = "\"file\"",
            FileName = "\"ptt.wav\"",
        };
        form.Add(file);

        if (mode == WhisperMode.Gateway)
        {
            form.Add(new StringContent(gatewayCorrection ? "true" : "false"), "correct");
        }
        else
        {
            form.Add(new StringContent("json"), "response_format");

            // whisper.cpp nimmt ohne Angabe Englisch an - ein deutsches Diktat kaeme
            // uebersetzt zurueck. Das Gateway setzt dort "auto", also hier genauso.
            var sprache = (cfg.Language ?? "").Trim();
            if (sprache.Length == 0 && mode == WhisperMode.WhisperCpp) sprache = "auto";
            if (sprache.Length > 0) form.Add(new StringContent(sprache), "language");

            // Das Modell benennt nur die OpenAI-Route; whisper.cpp laedt seins selbst.
            if (mode == WhisperMode.OpenAi)
                form.Add(new StringContent(string.IsNullOrWhiteSpace(cfg.Model) ? "whisper-1" : cfg.Model), "model");

            // Begriffsvorgabe gibt es nur hier: das Gateway kennt das Feld nicht, und seine
            // Schnittstelle bleibt unangetastet, damit die alte Installation weiterläuft.
            if (cfg.SendVocabularyToWhisper)
            {
                var hint = Vocabulary.WhisperPrompt(cfg);
                if (!string.IsNullOrWhiteSpace(hint)) form.Add(new StringContent(hint), "prompt");
            }
        }

        using var resp = await Http.PostAsync(url, form, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException("HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase + " - " +
                                           Shorten(body));

        var text = ExtractText(body);

        // whisper.cpp trennt seine Abschnitte durch Zeilenumbrueche. Das Gateway hat sie
        // immer zu einer Zeile zusammengezogen; bleiben sie stehen, schickt ein Enter
        // mitten im Diktat die Eingabemaske ab. Also hier dasselbe tun.
        if (mode != WhisperMode.Gateway) text = OneLine(text);
        return text;
    }

    /// <summary>Laedt im laufenden whisper.cpp ein anderes Modell. Der Pfad gilt auf
    /// dem Server, nicht hier. Liefert leer bei Erfolg, sonst den Grund.</summary>
    public static async Task<string> LoadModelAsync(string baseUrl, string modelPath,
                                                    CancellationToken ct = default)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.EndsWith("/inference", StringComparison.OrdinalIgnoreCase))
            b = b.Substring(0, b.Length - "/inference".Length);

        try
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent(modelPath ?? ""), "model" },
            };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // Ein grosses Modell braucht zum Laden seine Zeit.
            cts.CancelAfter(TimeSpan.FromMinutes(5));
            using var resp = await Http.PostAsync(b + "/load", form, cts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode) return "";
            var rumpf = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            return "HTTP " + (int)resp.StatusCode + " " + Shorten(rumpf);
        }
        catch (Exception ex)
        {
            return ex.GetBaseException().Message;
        }
    }

    /// <summary>Eine Sekunde Stille hinschicken: antwortet der Dienst, ist das Modell
    /// wirklich geladen und nicht nur angenommen worden.</summary>
    public static async Task<string> TestAsync(AppConfig cfg, CancellationToken ct = default)
    {
        if (WhisperModes.Parse(cfg.EndpointType) == WhisperMode.Local)
            return await LocalWhisper.TestAsync(cfg, ct).ConfigureAwait(false);

        try
        {
            await TranscribeAsync(Wav.Silence(TimeSpan.FromSeconds(1)), cfg, false, null, ct).ConfigureAwait(false);
            return "";
        }
        catch (Exception ex)
        {
            return ex.GetBaseException().Message;
        }
    }

    /// <summary>Aus mehreren Abschnitten eine Zeile machen, ohne Doppelabstaende.</summary>
    public static string OneLine(string s) =>
        string.IsNullOrEmpty(s) ? "" : Regex.Replace(s, @"\s+", " ").Trim();

    public static string BuildUrl(AppConfig cfg)
    {
        var b = (cfg.GatewayUrl ?? "").Trim().TrimEnd('/');
        switch (WhisperModes.Parse(cfg.EndpointType))
        {
            case WhisperMode.Local:
                // Kein Dienst, keine Adresse. Wer hier landet, hat den Abzweig verpasst.
                return "";
            case WhisperMode.OpenAi:
                if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) b = b.Substring(0, b.Length - 3);
                return b + "/v1/audio/transcriptions";
            case WhisperMode.WhisperCpp:
                // Wer die Adresse samt Route eintraegt, soll sie nicht doppelt bekommen.
                return b.EndsWith("/inference", StringComparison.OrdinalIgnoreCase) ? b : b + "/inference";
            default:
                return b.EndsWith("/api/transcribe", StringComparison.OrdinalIgnoreCase) ? b : b + "/api/transcribe";
        }
    }

    private static string ExtractText(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                return (t.GetString() ?? "").Trim();
        }
        catch (JsonException)
        {
            // Manche Server antworten mit reinem Text.
            return body.Trim();
        }
        return "";
    }

    private static string Shorten(string s) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= 200 ? s : s.Substring(0, 200) + "...");

    /// <summary>Erreichbarkeitspruefung fuer Menue und Einstellungsdialog. Sagt nicht
    /// nur, ob etwas antwortet, sondern auch was - ein Dienst am falschen Port faellt
    /// damit sofort auf.</summary>
    public static Task<string> PingAsync(AppConfig cfg)
    {
        if (WhisperModes.Parse(cfg.EndpointType) != WhisperMode.Local)
            return ServiceProbe.DescribeAsync(cfg.GatewayUrl);

        if (!cfg.LocalReady)
            return Task.FromResult("Auf diesem Rechner - aber kein Modell vorhanden.");

        // Vor dem ersten Laden steht noch nicht fest, welche Bibliothek greift.
        return Task.FromResult(LocalWhisper.Ready
            ? "Erreichbar: auf diesem Rechner, " + cfg.LocalModel + " \u00fcber " + LocalWhisper.Backend
            : "Erreichbar: auf diesem Rechner, " + cfg.LocalModel);
    }
}
