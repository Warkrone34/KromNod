using System.Net.Http;
using System.Text;
using System.Text.Json;
using KromNod.Models;

namespace KromNod.Services.Providers;

/// <summary>
/// Razer Chroma REST SDK client (http://localhost:54235/razer/chromasdk).
/// Syncs keyboard, mouse, mousepad, headset, keypad, and ChromaLink zones.
/// </summary>
public sealed class RazerChromaProvider : ILightingProvider
{
    private const string InitUrl = "http://localhost:54235/razer/chromasdk";
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private string? _sessionUri;
    private System.Threading.Timer? _heartbeat;
    private bool _connected;
    private DateTime _lastWriteUtc = DateTime.MinValue;

    public string ProviderKey => "razer";
    public bool Connected => _connected;
    public string StatusMessage { get; private set; } = "Disconnected";
    public event Action? Changed;

    public bool HandlesProtocol(string protocol) => protocol == "razer";

    public bool IsConnected(UniversalLightDevice device) => _connected;

    public async Task<bool> ConnectAsync()
    {
        Disconnect();
        try
        {
            string body = "{\"title\":\"KromNod\",\"description\":\"Universal RGB Synchronization\",\"author\":{\"name\":\"Warkrone34\",\"contact\":\"github.com/Warkrone34\"},\"device_supported\":[\"keyboard\",\"mouse\",\"headset\",\"mousepad\",\"keypad\",\"chromalink\"],\"category\":\"application\"}";
            using var resp = await _http.PostAsync(InitUrl, new StringContent(body, Encoding.UTF8, "application/json"));
            if (!resp.IsSuccessStatusCode)
            {
                StatusMessage = "Razer Synapse Chroma SDK not active";
                Changed?.Invoke();
                return false;
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("uri", out var uriProp))
                return false;

            _sessionUri = uriProp.GetString();
            if (string.IsNullOrWhiteSpace(_sessionUri)) return false;

            _connected = true;
            StatusMessage = "Connected to Razer Chroma";
            _heartbeat = new System.Threading.Timer(async _ =>
            {
                if (!_connected || string.IsNullOrEmpty(_sessionUri)) return;
                try { await _http.PutAsync($"{_sessionUri}/heartbeat", null); }
                catch { Disconnect(); Changed?.Invoke(); }
            }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

            Changed?.Invoke();
            return true;
        }
        catch
        {
            StatusMessage = "Razer Chroma unreachable";
            Changed?.Invoke();
            return false;
        }
    }

    public void Disconnect()
    {
        _connected = false;
        _heartbeat?.Dispose();
        _heartbeat = null;
        if (!string.IsNullOrEmpty(_sessionUri))
        {
            try { _ = _http.DeleteAsync(_sessionUri); } catch { }
            _sessionUri = null;
        }
    }

    public async Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        if (!_connected || string.IsNullOrEmpty(_sessionUri)) return false;
        if (!force && (DateTime.UtcNow - _lastWriteUtc).TotalMilliseconds < 50) return false;
        _lastWriteUtc = DateTime.UtcNow;

        // Chroma uses 0x00BBGGRR packed integer
        int bgr = ((Math.Clamp(b, 0, 255) << 16) | (Math.Clamp(g, 0, 255) << 8) | Math.Clamp(r, 0, 255));
        string payload = $"{{\"effect\":\"CHROMA_STATIC\",\"param\":{{\"color\":{bgr}}}}}";
        string endpoint = device.Address switch
        {
            "keyboard" => "keyboard",
            "mouse" => "mouse",
            "mousepad" => "mousepad",
            "headset" => "headset",
            "keypad" => "keypad",
            _ => "chromalink"
        };

        try
        {
            using var resp = await _http.PutAsync($"{_sessionUri}/{endpoint}", new StringContent(payload, Encoding.UTF8, "application/json"));
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            Disconnect();
            Changed?.Invoke();
            return false;
        }
    }

    public Task<bool> SendPowerAsync(UniversalLightDevice device, bool on) =>
        SendColorAsync(device, on ? 236 : 0, on ? 169 : 0, on ? 70 : 0, force: true);

    public void Dispose()
    {
        Disconnect();
        _http.Dispose();
    }
}
