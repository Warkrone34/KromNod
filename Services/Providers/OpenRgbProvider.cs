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
    private const uint CmdUpdateZoneLeds = 1051;
    private const uint CmdSetCustomMode = 1100;

    private TcpClient? _client;
    private NetworkStream? _stream;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private readonly Dictionary<string, int> _zoneLedCounts = new();
    private bool _connected;
    private uint _protocolVersion = 3;

    public string ProviderKey => "openrgb";
    public bool Connected => _connected;
    public string StatusMessage { get; private set; } = "Disconnected";
    public event Action? Changed;

    public bool HandlesProtocol(string protocol) => protocol == "openrgb";

    public bool IsConnected(UniversalLightDevice device) => _connected;

    public async Task<List<(string Address, string Name, int LedCount)>> ConnectAndEnumerateAsync(string host, int port)
    {
        var result = new List<(string, string, int)>();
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
            _zoneLedCounts.Clear();

            for (int i = 0; i < count && i < 32; i++)
            {
                await SendPacketAsync((uint)i, CmdRequestControllerData, BitConverter.GetBytes(_protocolVersion));
                var dataReply = await ReadPacketAsync();
                if (!dataReply.HasValue || dataReply.Value.Payload.Length < 12) continue;

                var parsed = ParseControllerZones(dataReply.Value.Payload, _protocolVersion, out string ctrlName, out int totalLeds);
                if (parsed.Count >= 2)
                {
                    foreach (var (zoneIdx, zoneName, zLeds) in parsed)
                    {
                        string addr = $"{i}:{zoneIdx}";
                        _zoneLedCounts[addr] = Math.Max(1, zLeds);
                        result.Add((addr, $"{ctrlName} · {zoneName}", Math.Max(1, zLeds)));
                    }
                }
                else
                {
                    string addr = i.ToString();
                    _zoneLedCounts[addr] = Math.Max(1, totalLeds);
                    result.Add((addr, ctrlName, Math.Max(1, totalLeds)));
                }

                // Switch controller to direct/custom mode safely
                await SendPacketAsync((uint)i, CmdSetCustomMode, Array.Empty<byte>());
            }

            _connected = true;
            StatusMessage = $"{result.Count} OpenRGB zones connected";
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

    private static bool TrySkipString(byte[] buf, ref int pos)
    {
        if (pos + 2 > buf.Length) return false;
        ushort len = BitConverter.ToUInt16(buf, pos);
        pos += 2;
        if (pos + len > buf.Length) return false;
        pos += len;
        return true;
    }

    private static bool TryReadString(byte[] buf, ref int pos, out string value)
    {
        value = "";
        if (pos + 2 > buf.Length) return false;
        ushort len = BitConverter.ToUInt16(buf, pos);
        pos += 2;
        if (pos + len > buf.Length) return false;
        value = len > 0 ? Encoding.UTF8.GetString(buf, pos, len).TrimEnd('\0') : "";
        pos += len;
        return true;
    }

    private static List<(int ZoneIndex, string Name, int LedCount)> ParseControllerZones(
        byte[] buf, uint protoVer, out string ctrlName, out int totalLeds)
    {
        ctrlName = "OpenRGB Device";
        totalLeds = 12;
        var zones = new List<(int, string, int)>();
        try
        {
            int pos = 4 + 4; // data_size + device_type
            if (!TryReadString(buf, ref pos, out string parsedName)) return zones;
            if (!string.IsNullOrWhiteSpace(parsedName)) ctrlName = parsedName;

            if (protoVer >= 1 && !TrySkipString(buf, ref pos)) return zones; // vendor
            if (!TrySkipString(buf, ref pos)) return zones; // description
            if (!TrySkipString(buf, ref pos)) return zones; // version
            if (!TrySkipString(buf, ref pos)) return zones; // serial
            if (!TrySkipString(buf, ref pos)) return zones; // location

            if (pos + 2 + 4 > buf.Length) return zones;
            ushort numModes = BitConverter.ToUInt16(buf, pos); pos += 2;
            pos += 4; // active_mode

            for (int m = 0; m < numModes && m < 128; m++)
            {
                if (!TrySkipString(buf, ref pos)) return zones; // mode name
                if (pos + 4 > buf.Length) return zones;
                pos += 4; // mode value
                // mode_flags(4) + speed_min(4) + speed_max(4) + [brightness_min(4)+brightness_max(4) if v>=3] + colors_min(4) + colors_max(4) + speed(4) + [brightness(4) if v>=3] + direction(4) + color_mode(4)
                int fixedFields = protoVer >= 3 ? 11 * 4 : 8 * 4;
                if (pos + fixedFields + 2 > buf.Length) return zones;
                pos += fixedFields;
                ushort numModeColors = BitConverter.ToUInt16(buf, pos); pos += 2;
                int colorBytes = numModeColors * 4;
                if (pos + colorBytes > buf.Length) return zones;
                pos += colorBytes;
            }

            if (pos + 2 > buf.Length) return zones;
            ushort numZones = BitConverter.ToUInt16(buf, pos); pos += 2;
            int sum = 0;
            for (int z = 0; z < numZones && z < 64; z++)
            {
                if (!TryReadString(buf, ref pos, out string zName)) break;
                if (pos + 4 + 4 + 4 + 4 + 2 > buf.Length) break;
                pos += 4; // zone_type
                pos += 4; // leds_min
                pos += 4; // leds_max
                uint zLeds = BitConverter.ToUInt32(buf, pos); pos += 4;
                ushort matrixLen = BitConverter.ToUInt16(buf, pos); pos += 2;
                if (pos + matrixLen > buf.Length) break;
                pos += matrixLen;

                int clamped = (int)Math.Min(zLeds, 256u);
                if (clamped > 0)
                {
                    sum += clamped;
                    zones.Add((z, string.IsNullOrWhiteSpace(zName) ? $"Zone {z + 1}" : zName, clamped));
                }
            }
            if (sum > 0) totalLeds = Math.Clamp(sum, 1, 256);
        }
        catch
        {
            return new List<(int, string, int)>();
        }
        return zones;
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

        int devIdx;
        int? zoneIdx = null;
        int sep = device.Address.IndexOf(':');
        if (sep > 0)
        {
            if (!int.TryParse(device.Address.AsSpan(0, sep), out devIdx) ||
                !int.TryParse(device.Address.AsSpan(sep + 1), out int parsedZone))
                return false;
            zoneIdx = parsedZone;
        }
        else if (!int.TryParse(device.Address, out devIdx))
        {
            return false;
        }

        int leds = Math.Clamp(device.LedCount > 0 ? device.LedCount : _zoneLedCounts.GetValueOrDefault(device.Address, 12), 1, 256);
        byte rr = (byte)Math.Clamp(r, 0, 255);
        byte gg = (byte)Math.Clamp(g, 0, 255);
        byte bb = (byte)Math.Clamp(b, 0, 255);

        byte[] payload;
        uint cmdId;
        if (zoneIdx.HasValue)
        {
            cmdId = CmdUpdateZoneLeds;
            payload = new byte[4 + 4 + 2 + leds * 4];
            BitConverter.GetBytes((uint)payload.Length).CopyTo(payload, 0);
            BitConverter.GetBytes((uint)zoneIdx.Value).CopyTo(payload, 4);
            BitConverter.GetBytes((ushort)leds).CopyTo(payload, 8);
            for (int i = 0; i < leds; i++)
            {
                int off = 10 + i * 4;
                payload[off] = rr;
                payload[off + 1] = gg;
                payload[off + 2] = bb;
                payload[off + 3] = 0;
            }
        }
        else
        {
            cmdId = CmdUpdateLeds;
            payload = new byte[4 + 2 + leds * 4];
            BitConverter.GetBytes((uint)payload.Length).CopyTo(payload, 0);
            BitConverter.GetBytes((ushort)leds).CopyTo(payload, 4);
            for (int i = 0; i < leds; i++)
            {
                int off = 6 + i * 4;
                payload[off] = rr;
                payload[off + 1] = gg;
                payload[off + 2] = bb;
                payload[off + 3] = 0;
            }
        }

        if (!await _ioLock.WaitAsync(0)) return false;
        try
        {
            await SendPacketAsync((uint)devIdx, cmdId, payload);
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
