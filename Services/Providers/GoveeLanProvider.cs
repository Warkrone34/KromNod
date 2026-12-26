using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using KromNod.Models;

namespace KromNod.Services.Providers;

/// <summary>
/// Govee Wi-Fi LAN API provider (UDP port 4003 control, multicast 239.255.255.250:4001 discovery).
/// </summary>
public sealed class GoveeLanProvider : ILightingProvider
{
    private const int ControlPort = 4003;
    private const int ScanPort = 4001;
    private const int ListenPort = 4002;
    private readonly UdpClient _udp = new();

    public string ProviderKey => "govee_lan";

    public bool HandlesProtocol(string protocol) => protocol == "govee_lan";

    public bool IsConnected(UniversalLightDevice device) =>
        IPAddress.TryParse(device.Address?.Trim(), out _);

    public async Task<List<(string Ip, string Model)>> DiscoverAsync(int timeoutMs = 2000)
    {
        var found = new Dictionary<string, string>();
        try
        {
            using var listener = new UdpClient(new IPEndPoint(IPAddress.Any, ListenPort));
            listener.Client.ReceiveTimeout = timeoutMs;
            var scanPayload = Encoding.UTF8.GetBytes("{\"msg\":{\"cmd\":\"scan\",\"data\":{\"account_topic\":\"reserve\"}}}");
            await listener.SendAsync(scanPayload, scanPayload.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), ScanPort));

            var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                var remaining = (int)(end - DateTime.UtcNow).TotalMilliseconds;
                if (remaining <= 0) break;
                using var cts = new CancellationTokenSource(remaining);
                var res = await listener.ReceiveAsync(cts.Token);
                var ip = res.RemoteEndPoint.Address.ToString();
                string model = "Govee LAN";
                try
                {
                    using var doc = JsonDocument.Parse(res.Buffer);
                    if (doc.RootElement.TryGetProperty("msg", out var m) &&
                        m.TryGetProperty("data", out var d) &&
                        d.TryGetProperty("sku", out var sku))
                    {
                        model = sku.GetString() ?? model;
                    }
                }
                catch { }
                found[ip] = model;
            }
        }
        catch { }

        return found.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    public async Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        if (!IPAddress.TryParse(device.Address?.Trim(), out var ip))
            return false;

        string json = $"{{\"msg\":{{\"cmd\":\"colorwc\",\"data\":{{\"color\":{{\"r\":{Math.Clamp(r, 0, 255)},\"g\":{Math.Clamp(g, 0, 255)},\"b\":{Math.Clamp(b, 0, 255)}}},\"colorTemInKelvin\":0}}}}}}";
        var bytes = Encoding.UTF8.GetBytes(json);
        try
        {
            await _udp.SendAsync(bytes, bytes.Length, new IPEndPoint(ip, ControlPort));
            device.Connected = true;
            return true;
        }
        catch
        {
            device.Connected = false;
            return false;
        }
    }

    public async Task<bool> SendPowerAsync(UniversalLightDevice device, bool on)
    {
        if (!IPAddress.TryParse(device.Address?.Trim(), out var ip))
            return false;

        string json = $"{{\"msg\":{{\"cmd\":\"turn\",\"data\":{{\"value\":{(on ? 1 : 0)}}}}}}}";
        var bytes = Encoding.UTF8.GetBytes(json);
        try
        {
            await _udp.SendAsync(bytes, bytes.Length, new IPEndPoint(ip, ControlPort));
            device.Connected = true;
            return true;
        }
        catch
        {
            device.Connected = false;
            return false;
        }
    }

    public void Dispose() => _udp.Dispose();
}
