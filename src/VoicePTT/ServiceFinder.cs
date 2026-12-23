using System.Net.Sockets;

namespace VoicePTT;

/// <summary>Sucht Whisper und LLM im Netz, wenn die eingetragene Adresse nicht mehr
/// stimmt. Beim Modellwechsel verschiebt sich gern der Port - gefunden wird er
/// anhand des Fingerabdrucks, nicht geraten.
///
/// Erst ein TCP-Verbindungsversuch je Port, nur bei offenen Ports die HTTP-Abfrage:
/// Hundert geschlossene Ports kosten so Millisekunden statt Sekunden.</summary>
public static class ServiceFinder
{
    public sealed class Fund
    {
        public ServiceKind Kind { get; init; }
        public string Url { get; init; }
        public string Host { get; init; }
        public int Port { get; init; }

        public override string ToString() => Beschreibung(Kind) + " auf " + Host + ":" + Port;

        public static string Beschreibung(ServiceKind k) => k switch
        {
            ServiceKind.WhisperCpp => "whisper.cpp",
            ServiceKind.Gateway => "Gateway",
            ServiceKind.Llm => "LLM",
            _ => "unbekannt",
        };
    }

    /// <summary>Gleichzeitige Verbindungsversuche. Genug, um schnell zu sein, wenig
    /// genug, um weder den eigenen Rechner noch das Netz zu belasten.</summary>
    private const int Gleichzeitig = 32;

    public static async Task<List<Fund>> ScanAsync(AppConfig cfg, CancellationToken ct = default)
    {
        var hosts = (cfg.ServiceHosts ?? new List<string>())
            .Select(h => (h ?? "").Trim())
            .Where(h => h.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (hosts.Count == 0) return new List<Fund>();

        var von = Math.Min(cfg.ScanFrom, cfg.ScanTo);
        var bis = Math.Max(cfg.ScanFrom, cfg.ScanTo);

        var ziele = new List<(string Host, int Port)>();
        foreach (var h in hosts)
            for (var p = von; p <= bis; p++)
                ziele.Add((h, p));

        Log.Write("Suche:", ziele.Count.ToString(), "Adressen auf", string.Join(", ", hosts),
                  "Ports " + von + "-" + bis + ".");

        var offen = new List<(string Host, int Port)>();
        using (var tor = new SemaphoreSlim(Gleichzeitig))
        {
            var pruefungen = ziele.Select(async z =>
            {
                await tor.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (await TcpOffenAsync(z.Host, z.Port, 700, ct).ConfigureAwait(false))
                        lock (offen) offen.Add(z);
                }
                finally { tor.Release(); }
            });
            await Task.WhenAll(pruefungen).ConfigureAwait(false);
        }

        var funde = new List<Fund>();
        foreach (var z in offen.OrderBy(z => z.Host).ThenBy(z => z.Port))
        {
            var url = "http://" + z.Host + ":" + z.Port;
            var art = await ServiceProbe.IdentifyAsync(url, 2500, ct).ConfigureAwait(false);
            if (art == ServiceKind.Unknown) continue;

            // Eine Modellliste macht noch kein Sprachmodell - nachfragen.
            if (art == ServiceKind.Llm && !await ServiceProbe.ChatWorksAsync(url, 20000, ct).ConfigureAwait(false))
            {
                Log.Write("Suche:", url, "fuehrt Modelle auf, beantwortet aber keine Anfrage - uebergangen.");
                continue;
            }

            funde.Add(new Fund { Kind = art, Url = url, Host = z.Host, Port = z.Port });
        }

        Log.Write("Suche beendet:", offen.Count.ToString(), "offene Ports,",
                  funde.Count == 0 ? "nichts Passendes." : "gefunden: " + string.Join(", ", funde));
        return funde;
    }

    /// <summary>Nimmt dort jemand Verbindungen an? Mehr will dieser Schritt nicht wissen.</summary>
    private static async Task<bool> TcpOffenAsync(string host, int port, int timeoutMs, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try
        {
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }
}
