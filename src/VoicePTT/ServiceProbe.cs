using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace VoicePTT;

/// <summary>Was antwortet unter einer Adresse? Die Dienste weisen sich selbst aus,
/// deshalb ist das Erkennen kein Raten: whisper.cpp nennt sich im Seitentitel, das
/// Gateway hat /api/status, ein LLM meldet eine Modellliste.</summary>
public enum ServiceKind
{
    Unknown,
    WhisperCpp,
    Gateway,
    Llm,
}

public static class ServiceProbe
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false });

    /// <summary>Fragt eine Adresse ab und sagt, was dort lauscht. Antwortet niemandem
    /// mit einer Ausnahme - eine tote Adresse ist <see cref="ServiceKind.Unknown"/>.</summary>
    public static async Task<ServiceKind> IdentifyAsync(string baseUrl, int timeoutMs = 2000,
                                                        CancellationToken ct = default)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.Length == 0) return ServiceKind.Unknown;

        // Erst die Startseite: whisper.cpp verraet sich dort am Titel, und der Aufruf
        // kostet nichts. Danach die beiden JSON-Auskuenfte.
        var seite = await LiesAsync(b + "/", timeoutMs, ct).ConfigureAwait(false);
        if (seite != null && seite.Contains("Whisper.cpp Server", StringComparison.OrdinalIgnoreCase))
            return ServiceKind.WhisperCpp;

        var status = await LiesAsync(b + "/api/status", timeoutMs, ct).ConfigureAwait(false);
        if (status != null && Hat(status, "whisper_running")) return ServiceKind.Gateway;

        var modelle = await LiesAsync(b + "/v1/models", timeoutMs, ct).ConfigureAwait(false);
        if (modelle != null && Models(modelle).Count > 0) return ServiceKind.Llm;

        return ServiceKind.Unknown;
    }

    /// <summary>Klartext fuer Menue und Einstellungsdialog.</summary>
    public static async Task<string> DescribeAsync(string baseUrl, int timeoutMs = 6000,
                                                   CancellationToken ct = default)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.Length == 0) return "Keine Adresse angegeben.";

        var art = await IdentifyAsync(b, timeoutMs, ct).ConfigureAwait(false);
        switch (art)
        {
            case ServiceKind.WhisperCpp:
                return "Erreichbar: whisper.cpp" + await WhisperModellAsync(b, timeoutMs, ct).ConfigureAwait(false);
            case ServiceKind.Gateway:
                var s = await LiesAsync(b + "/api/status", timeoutMs, ct).ConfigureAwait(false);
                var modell = Feld(s, "active_model");
                return "Erreichbar: Gateway" + (modell.Length > 0 ? ", Modell " + modell : "");
            case ServiceKind.Llm:
                var m = await LiesAsync(b + "/v1/models", timeoutMs, ct).ConfigureAwait(false);
                return "Erreichbar: LLM, Modelle " + string.Join(", ", Models(m));
            default:
                return "Nicht erreichbar oder unbekannter Dienst.";
        }
    }

    /// <summary>Die geladene Modelldatei steht im Formular der Startseite, sonst nirgends.</summary>
    private static async Task<string> WhisperModellAsync(string b, int timeoutMs, CancellationToken ct)
    {
        var seite = await LiesAsync(b + "/", timeoutMs, ct).ConfigureAwait(false);
        if (seite == null) return "";
        var i = seite.IndexOf("ggml-", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return "";
        var ende = i;
        while (ende < seite.Length && !char.IsWhiteSpace(seite[ende]) &&
               seite[ende] != '"' && seite[ende] != '<' && seite[ende] != '\'') ende++;
        return ", " + seite.Substring(i, ende - i);
    }

    /// <summary>Antwortet dort wirklich ein Sprachmodell? Eine Modellliste allein
    /// beweist das nicht: Der Sprachausgabedienst fuehrt seine Stimmen genauso auf
    /// und lehnt erst den eigentlichen Aufruf ab. Also wird gefragt - ein Token.</summary>
    public static async Task<bool> ChatWorksAsync(string baseUrl, int timeoutMs = 20000,
                                                  CancellationToken ct = default)
    {
        var b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) b = b.Substring(0, b.Length - 3);

        // Manche Dienste verlangen die genaue Modellkennung, andere ignorieren sie.
        var liste = await LiesAsync(b + "/v1/models", timeoutMs, ct).ConfigureAwait(false);
        var kennung = liste == null ? "" : Models(liste).FirstOrDefault() ?? "";

        var rumpf = "{\"model\":" + JsonSerializer.Serialize(kennung) +
                    ",\"messages\":[{\"role\":\"user\",\"content\":\"ping\"}]" +
                    ",\"max_tokens\":1,\"stream\":false}";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var inhalt = new StringContent(rumpf, Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(b + "/v1/chat/completions", inhalt, cts.Token)
                                      .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            var antwort = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(antwort);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("choices", out var c) &&
                   c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0;
        }
        catch
        {
            return false;
        }
    }

    public static List<string> Models(string json)
    {
        var ids = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var e in data.EnumerateArray())
                    if (e.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                        ids.Add(id.GetString());
        }
        catch (JsonException) { }
        return ids;
    }

    private static bool Hat(string json, string feld)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(feld, out _);
        }
        catch (JsonException) { return false; }
    }

    private static string Feld(string json, string feld)
    {
        if (json == null) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(feld, out var e) && e.ValueKind == JsonValueKind.String
                       ? e.GetString() ?? "" : "";
        }
        catch (JsonException) { return ""; }
    }

    /// <summary>Liest eine Adresse und liefert null, wenn dort nichts Brauchbares steht.
    /// Bewusst ohne Ausnahmen: Beim Absuchen von hundert Ports sind die meisten tot.</summary>
    private static async Task<string> LiesAsync(string url, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            using var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            // Mehr als die ersten Kilobytes braucht kein Fingerabdruck.
            return text.Length <= 8192 ? text : text.Substring(0, 8192);
        }
        catch
        {
            return null;
        }
    }
}
