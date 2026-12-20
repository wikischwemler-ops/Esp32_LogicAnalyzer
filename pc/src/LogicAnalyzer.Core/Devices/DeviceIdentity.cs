using System.IO.Ports;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LogicAnalyzer.Core.Devices;

/// <summary>Was ein ESP32 Logic Analyzer ab Firmware 0.2 über sich meldet.</summary>
/// <param name="Wifi">"home" = im Heimnetz, "own" = eigenes WLAN offen, "connecting", "off" = WLAN aus (USB-Betrieb).</param>
/// <param name="Dev">Entwicklermodus (Testsignale auf freien Pins): 1 an, 0 aus, -1 = Firmware meldet ihn nicht.</param>
public sealed record DeviceIdentity(string Name, string Serial, string Version, string Wifi, string Ssid, string Ip, int Dev = -1)
{
    /// <summary>Kurz für die Statuszeile: „ESP32-LA-600D · SN 1020BA71600C · FW 0.2.0“, im Entwicklermodus mit „· Dev“.</summary>
    public string Summary => $"{Name} · SN {Serial} · FW {Version}" + (Dev == 1 ? " · Dev" : "");

    public static DeviceIdentity? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string Get(string n) => r.TryGetProperty(n, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";
            if (Get("device") != "ESP32 Logic Analyzer") return null;
            int dev = r.TryGetProperty("dev", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : -1;
            return new(Get("name"), Get("serial"), Get("version"), Get("wifi"), Get("ssid"), Get("ip"), dev);
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Ein WLAN, das der ESP32 sieht.</summary>
public sealed record WifiNetwork(string Ssid, int Rssi, bool Locked);

/// <summary>
/// Erweiterte Befehle über USB: Byte 0xE0, eine Textzeile, Antwort „LA:{json}“. Ältere Firmware antwortet nicht.
/// </summary>
public static class DeviceCommands
{
    public const byte ExtLine = 0xE0;
    public const int DiscoverPort = 48890;

    /// <summary>Port so öffnen, dass der ESP32 nicht neu startet (DTR und RTS bleiben aus).</summary>
    public static SerialPort OpenQuiet(string portName, int baud = SumpDevice.DefaultBaud)
    {
        var port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 100, WriteTimeout = 1000, DtrEnable = false, RtsEnable = false,
        };
        port.Open();
        return port;
    }

    /// <summary>Befehl schicken und die Antwortzeile als JSON zurückgeben, sonst null.</summary>
    public static string? Send(Stream stream, string line, TimeSpan timeout)
    {
        var cmd = new byte[1 + Encoding.UTF8.GetByteCount(line) + 1];
        cmd[0] = ExtLine;
        Encoding.UTF8.GetBytes(line, 0, line.Length, cmd, 1);
        cmd[^1] = (byte)'\n';
        stream.Write(cmd, 0, cmd.Length);
        stream.Flush();
        var got = new List<byte>();
        var end = DateTime.UtcNow + timeout;
        var buf = new byte[512];
        while (DateTime.UtcNow < end)
        {
            int n;
            try { n = stream.Read(buf, 0, buf.Length); }
            catch (TimeoutException) { continue; }
            catch (IOException) { continue; }
            got.AddRange(buf.AsSpan(0, n).ToArray());
            int nl = got.IndexOf((byte)'\n');
            if (nl < 0) continue;
            string text = Encoding.UTF8.GetString(got.ToArray(), 0, nl);
            int start = text.IndexOf("LA:", StringComparison.Ordinal);
            return start >= 0 ? text[(start + 3)..] : null;
        }
        return null;
    }

    /// <summary>Fragt einen COM-Port: Ist dort ein ESP32 Logic Analyzer mit Kennung? Port nur kurz offen.</summary>
    /// <summary>Antwort auf „dev“: 1 = Entwicklermodus an, 0 = aus, -1 = keine oder unlesbare Antwort.</summary>
    public static int DevState(string? reply)
    {
        if (reply == null) return -1;
        try
        {
            using var doc = JsonDocument.Parse(reply);
            return doc.RootElement.TryGetProperty("dev", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : -1;
        }
        catch (JsonException) { return -1; }
    }

    public static DeviceIdentity? QueryPort(string portName, TimeSpan timeout)
    {
        try
        {
            using var port = OpenQuiet(portName);
            port.DiscardInBuffer();
            var reply = Send(port.BaseStream, "info", timeout);
            return reply == null ? null : DeviceIdentity.Parse(reply);
        }
        catch { return null; }
    }

    public static List<WifiNetwork> ParseNetworks(string? json)
    {
        var list = new List<WifiNetwork>();
        if (json == null) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("nets", out var nets))
                foreach (var n in nets.EnumerateArray())
                    list.Add(new(n.GetProperty("ssid").GetString() ?? "", n.GetProperty("rssi").GetInt32(), n.GetProperty("lock").GetBoolean()));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        return list;
    }

    public static string WifiCommand(string ssid, string password) =>
        "wifi " + JsonSerializer.Serialize(new { ssid, pass = password });

    public static bool IsOk(string? json)
    {
        if (json == null) return false;
        try { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean(); }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// Sucht ESP32 im WLAN: Rundruf und zusätzlich jede Adresse des eigenen Netzes einzeln (manche Router geben
    /// den Rundruf zwischen Heim- und Gastnetz nicht weiter). Bekannte Adressen werden zuerst gefragt.
    /// </summary>
    public static async Task<List<(DeviceIdentity Id, string Ip)>> DiscoverAsync(IEnumerable<string> knownHosts, TimeSpan wait, CancellationToken ct = default)
    {
        var found = new Dictionary<string, (DeviceIdentity, string)>();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        byte[] probe = Encoding.ASCII.GetBytes("LA-DISCOVER");
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        foreach (var h in knownHosts) if (IPAddress.TryParse(h, out var a)) targets.Add(a);
        foreach (var (addr, mask) in LocalNetworks())
        {
            byte[] a = addr.GetAddressBytes(), m = mask.GetAddressBytes();
            targets.Add(new IPAddress(a.Zip(m, (x, y) => (byte)(x | ~y)).ToArray())); // Rundruf ins eigene Netz
            if (m[0] == 255 && m[1] == 255 && m[2] == 255) // /24: alle Adressen einzeln
                for (int i = 1; i < 255; i++) targets.Add(new IPAddress([a[0], a[1], a[2], (byte)i]));
        }
        var receive = Task.Run(async () =>
        {
            var end = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < end && !ct.IsCancellationRequested)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(end - DateTime.UtcNow);
                try
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    var id = DeviceIdentity.Parse(Encoding.UTF8.GetString(r.Buffer));
                    if (id != null) lock (found) found[id.Serial] = (id, r.RemoteEndPoint.Address.ToString());
                }
                catch (OperationCanceledException) { break; }
                catch (SocketException) { }
            }
        }, ct);
        // zweimal senden: beim ersten Mal muss Windows die Adressen erst auflösen (ARP)
        for (int round = 0; round < 2; round++)
        {
            foreach (var t in targets.Distinct())
            {
                try { await udp.SendAsync(probe, new IPEndPoint(t, DiscoverPort), ct); }
                catch (SocketException) { }
            }
            if (round == 0) await Task.Delay(wait / 2, ct);
        }
        await receive;
        lock (found) return found.Values.OrderBy(v => v.Item1.Name).ToList();
    }

    private static IEnumerable<(IPAddress Addr, IPAddress Mask)> LocalNetworks() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork && u.IPv4Mask != null)
            .Select(u => (u.Address, u.IPv4Mask));
}
