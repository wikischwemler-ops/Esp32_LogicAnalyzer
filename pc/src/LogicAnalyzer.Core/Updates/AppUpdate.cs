using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using static LogicAnalyzer.Core.Loc;

namespace LogicAnalyzer.Core.Updates;

/// <summary>Neueste Version auf GitHub: Nummer, Setup zum Laden, dessen SHA-256 (falls GitHub ihn nennt) und die Seite.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string SetupName, string SetupUrl, long SetupSize, string? Sha256, string PageUrl);

/// <summary>
/// Prüft die GitHub-Releases auf eine neuere Version der App und lädt das Setup.
/// Es werden keine Daten über den Nutzer gesendet, nur ein allgemeiner User-Agent.
/// </summary>
public static class AppUpdate
{
    public const string LatestUrl = "https://api.github.com/repos/wikischwemler-ops/Esp32_LogicAnalyzer/releases/latest";
    /// <summary>Versionen bis 0.5.1 kennen nur den ersten Namen, deshalb heißt das Setup weiter so.</summary>
    private static readonly string[] SetupPrefixes = ["Esp32LogicAnalyzer-Setup-", "Esp32_LogicAnalyzer-Setup-"];

    /// <summary>„v0.3.0“ oder „0.3.0+abc“ → 0.3.0; sonst null.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(['+', '-', ' ']);
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); // 0.3 == 0.3.0
    }

    /// <summary>Antwort von „releases/latest“ lesen; null, wenn kein Setup dabei ist.</summary>
    public static ReleaseInfo? ParseLatest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
            if (r.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
            string tag = r.TryGetProperty("tag_name", out var tg) ? tg.GetString() ?? "" : "";
            var version = ParseVersion(tag);
            if (version == null || !r.TryGetProperty("assets", out var assets)) return null;
            string page = r.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            foreach (var a in assets.EnumerateArray())
            {
                string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (!SetupPrefixes.Any(known => name.StartsWith(known, StringComparison.OrdinalIgnoreCase)) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                string url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                if (!url.StartsWith("https://github.com/", StringComparison.Ordinal)) continue; // nur von GitHub laden
                long size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                string? sha = a.TryGetProperty("digest", out var dg) && dg.GetString() is string ds && ds.StartsWith("sha256:", StringComparison.Ordinal)
                    ? ds[7..].ToLowerInvariant() : null;
                return new ReleaseInfo(version, tag, name, url, size, sha, page);
            }
            return null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Gibt es eine neuere Version als <paramref name="current"/>?</summary>
    public static bool IsNewer(ReleaseInfo latest, Version current) => latest.Version > new Version(current.Major, current.Minor, Math.Max(0, current.Build));

    private static HttpClient NewClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Esp32LogicAnalyzer-Updater", "1"));
        return c;
    }

    /// <summary>Neueste Version von GitHub holen; null, wenn nichts zu finden oder keine Verbindung.</summary>
    public static async Task<ReleaseInfo?> FetchLatestAsync(CancellationToken ct)
    {
        try
        {
            using var c = NewClient();
            c.Timeout = TimeSpan.FromSeconds(10);
            c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return ParseLatest(await c.GetStringAsync(LatestUrl, ct));
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Setup in den Temp-Ordner laden und, wenn GitHub die Prüfsumme nennt, prüfen. Gibt den Dateipfad zurück.</summary>
    public static async Task<string> DownloadAsync(ReleaseInfo r, IProgress<double>? progress, CancellationToken ct)
    {
        string dir = Path.Combine(Path.GetTempPath(), "Esp32LogicAnalyzer-Update");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Path.GetFileName(r.SetupName));
        using var c = NewClient();
        using (var resp = await c.GetAsync(r.SetupUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? r.SetupSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(path);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        if (r.Sha256 != null)
        {
            string got;
            await using (var f = File.OpenRead(path)) got = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
            if (got != r.Sha256)
            {
                File.Delete(path);
                throw new IOException(Tr("Prüfsumme des Setups stimmt nicht – Download verworfen"));
            }
        }
        return path;
    }
}
