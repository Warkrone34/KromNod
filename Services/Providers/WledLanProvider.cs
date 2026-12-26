using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using KromNod.Models;

namespace KromNod.Services.Providers;

/// <summary>
/// Universal Wi-Fi WLED (ESP32 / ESP8266) controller using ultra-low-latency UDP DRGB (port 21324)
/// and HTTP JSON API (/json/state) for power state.
/// </summary>
public sealed class WledLanProvider : ILightingProvider
{
    private const int DrgbPort = 21324;
    private readonly UdpClient _udp = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public string ProviderKey => "wled";

    public bool HandlesProtocol(string protocol) => protocol == "wled";

    public bool IsConnected(UniversalLightDevice device) =>
        IPAddress.TryParse(device.Address?.Trim(), out _);

    public async Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        if (!IPAddress.TryParse(device.Address?.Trim(), out var ip))
            return false;

        int leds = Math.Clamp(device.LedCount > 0 ? device.LedCount : 30, 1, 300);
        // WLED DRGB header: [2 (DRGB), timeout seconds (2), R, G, B, ...]
        var pkt = new byte[2 + leds * 3];
        pkt[0] = 2;
        pkt[1] = 2;
        byte rr = (byte)Math.Clamp(r, 0, 255);
        byte gg = (byte)Math.Clamp(g, 0, 255);
        byte bb = (byte)Math.Clamp(b, 0, 255);
        for (int i = 0; i < leds; i++)
        {
            int off = 2 + i * 3;
            pkt[off] = rr;
            pkt[off + 1] = gg;
            pkt[off + 2] = bb;
        }

        try
        {
            await _udp.SendAsync(pkt, pkt.Length, new IPEndPoint(ip, DrgbPort));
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

        try
        {
            var body = new StringContent(on ? "{\"on\":true}" : "{\"on\":false}", Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync($"http://{ip}/json/state", body);
            device.Connected = resp.IsSuccessStatusCode;
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            device.Connected = false;
            return false;
        }
    }

    public void Dispose()
    {
        _udp.Dispose();
        _http.Dispose();
    }
}
