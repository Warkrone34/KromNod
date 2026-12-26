using System.IO;
using System.Net.Sockets;
using System.Text;
using KromNod.Models;

namespace KromNod.Services.Providers;

/// <summary>
/// OpenRGB SDK Server TCP client (default 127.0.0.1:6742, ORGB protocol v3).
/// Bridges ASUS Aura, Corsair, Razer, Logitech, Gigabyte, ASRock, SteelSeries, RAM, GPU and fans.
/// </summary>
public sealed class OpenRgbProvider : ILightingProvider
{
    private const uint CmdSetClientName = 50;
    private const uint CmdRequestControllerCount = 0;
    private const uint CmdRequestControllerData = 1;
    private const uint CmdRequestProtocolVersion = 40;
    private const uint CmdUpdateLeds = 1050;
    private const uint CmdSetCustomMode = 1100;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Dictionary<int, int> _controllerLedCounts = new();
    private bool _connected;
    private uint _protocolVersion = 3;

    public string ProviderKey => "openrgb";
    public bool Connected => _connected;
    public string StatusMessage { get; private set; } = "Disconnected";
    public event Action? Changed;

    public bool HandlesProtocol(string protocol) => protocol == "openrgb";

    public bool IsConnected(UniversalLightDevice device) => _connected;

    public async Task<List<(int Index, string Name, int LedCount)>> ConnectAndEnumerateAsync(string host, int port)
    {
        var result = new List<(int, string, int)>();
        Disconnect();

        try
        {
            var client = new TcpClient { NoDelay = true, SendTimeout = 2000, ReceiveTimeout = 2000 };
            using var cts = new CancellationTokenSource(2500);
            await client.ConnectAsync(host, port, cts.Token);

            _client = client;
            _stream = client.GetStream();

            await SendPacketAsync(0, CmdRequestProtocolVersion, BitConverter.GetBytes(3u));
            var verReply = await ReadPacketAsync();
            if (verReply.HasValue && verReply.Value.Payload.Length >= 4)
                _protocolVersion = Math.Min(3u, BitConverter.ToUInt32(verReply.Value.Payload, 0));

            await SendPacketAsync(0, CmdSetClientName, Encoding.ASCII.GetBytes("KromNod\0"));

            await SendPacketAsync(0, CmdRequestControllerCount, Array.Empty<byte>());
            var cntReply = await ReadPacketAsync();
            if (!cntReply.HasValue || cntReply.Value.Payload.Length < 4)
            {
                Disconnect();
                StatusMessage = "Invalid OpenRGB response";
                Changed?.Invoke();
                return result;
            }

            uint count = BitConverter.ToUInt32(cntReply.Value.Payload, 0);
            _controllerLedCounts.Clear();

            for (int i = 0; i < count && i < 32; i++)
            {
                await SendPacketAsync((uint)i, CmdRequestControllerData, BitConverter.GetBytes(_protocolVersion));
                var dataReply = await ReadPacketAsync();
                if (!dataReply.HasValue || dataReply.Value.Payload.Length < 12) continue;

                string name = ParseControllerName(dataReply.Value.Payload, out int ledCount);
                _controllerLedCounts[i] = Math.Max(1, ledCount);
                result.Add((i, name, Math.Max(1, ledCount)));

                // Switch controller to direct/custom mode safely
                await SendPacketAsync((uint)i, CmdSetCustomMode, Array.Empty<byte>());
            }

            _connected = true;
            StatusMessage = $"{result.Count} OpenRGB devices connected";
            Changed?.Invoke();
            return result;
        }
        catch (Exception ex)
        {
            Disconnect();
            StatusMessage = $"OpenRGB unreachable ({ex.Message})";
            Changed?.Invoke();
            return result;
        }
    }

    private static string ParseControllerName(byte[] buf, out int ledCount)
    {
        ledCount = 1;
        try
        {
            int pos = 4 + 4; // data_size + device_type
            ushort nameLen = BitConverter.ToUInt16(buf, pos); pos += 2;
            string name = nameLen > 0 && pos + nameLen <= buf.Length
                ? Encoding.UTF8.GetString(buf, pos, nameLen).TrimEnd('\0')
                : "OpenRGB Device";

            // Best-effort LED count estimate from packet tail scanning not required; use safe minimum
            ledCount = 12;
            return string.IsNullOrWhiteSpace(name) ? "OpenRGB Device" : name;
        }
        catch
        {
            return "OpenRGB Device";
        }
    }

    public void Disconnect()
    {
        _connected = false;
        try { _stream?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _stream = null;
        _client = null;
    }

    public async Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        if (!_connected || _stream == null) return false;
        if (!int.TryParse(device.Address, out int devIdx)) return false;

        int leds = Math.Clamp(device.LedCount > 0 ? device.LedCount : _controllerLedCounts.GetValueOrDefault(devIdx, 12), 1, 256);
        var payload = new byte[4 + 2 + leds * 4];
        BitConverter.GetBytes((uint)payload.Length).CopyTo(payload, 0);
        BitConverter.GetBytes((ushort)leds).CopyTo(payload, 4);
        for (int i = 0; i < leds; i++)
        {
            int off = 6 + i * 4;
            payload[off] = (byte)Math.Clamp(r, 0, 255);
            payload[off + 1] = (byte)Math.Clamp(g, 0, 255);
            payload[off + 2] = (byte)Math.Clamp(b, 0, 255);
            payload[off + 3] = 0;
        }

        if (!await _ioLock.WaitAsync(0)) return false;
        try
        {
            await SendPacketAsync((uint)devIdx, CmdUpdateLeds, payload);
            return true;
        }
        catch
        {
            Disconnect();
            Changed?.Invoke();
            return false;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public Task<bool> SendPowerAsync(UniversalLightDevice device, bool on) =>
        SendColorAsync(device, on ? 236 : 0, on ? 169 : 0, on ? 70 : 0, force: true);

    private async Task SendPacketAsync(uint devIdx, uint pktId, byte[] payload)
    {
        if (_stream == null) throw new IOException("No stream");
        var header = new byte[16];
        header[0] = (byte)'O'; header[1] = (byte)'R'; header[2] = (byte)'G'; header[3] = (byte)'B';
        BitConverter.GetBytes(devIdx).CopyTo(header, 4);
        BitConverter.GetBytes(pktId).CopyTo(header, 8);
        BitConverter.GetBytes((uint)payload.Length).CopyTo(header, 12);
        await _stream.WriteAsync(header);
        if (payload.Length > 0)
            await _stream.WriteAsync(payload);
    }

    private async Task<(uint Id, byte[] Payload)?> ReadPacketAsync()
    {
        if (_stream == null) return null;
        var header = new byte[16];
        if (!await ReadExactAsync(header, 16)) return null;
        if (header[0] != 'O' || header[1] != 'R' || header[2] != 'G' || header[3] != 'B') return null;
        uint id = BitConverter.ToUInt32(header, 8);
        uint size = BitConverter.ToUInt32(header, 12);
        if (size > 2_000_000) return null;
        var payload = new byte[size];
        if (size > 0 && !await ReadExactAsync(payload, (int)size)) return null;
        return (id, payload);
    }

    private async Task<bool> ReadExactAsync(byte[] buf, int count)
    {
        if (_stream == null) return false;
        int read = 0;
        while (read < count)
        {
            int n = await _stream.ReadAsync(buf.AsMemory(read, count - read));
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    public void Dispose() => Disconnect();
}
