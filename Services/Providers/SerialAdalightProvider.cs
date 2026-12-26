using System.Collections.Concurrent;
using System.IO.Ports;
using KromNod.Models;

namespace KromNod.Services.Providers;

/// <summary>
/// USB Serial Adalight provider (Arduino, ESP32, RP2040 LED controllers over COMx at 115200 baud).
/// </summary>
public sealed class SerialAdalightProvider : ILightingProvider
{
    private readonly ConcurrentDictionary<string, SerialPort> _ports = new();

    public string ProviderKey => "adalight";

    public bool HandlesProtocol(string protocol) => protocol == "adalight";

    public static string[] ListAvailablePorts()
    {
        try { return SerialPort.GetPortNames().OrderBy(x => x).ToArray(); }
        catch { return Array.Empty<string>(); }
    }

    public bool IsConnected(UniversalLightDevice device) =>
        _ports.TryGetValue(device.Address, out var sp) && sp.IsOpen;

    private SerialPort? EnsureOpen(string portName)
    {
        if (string.IsNullOrWhiteSpace(portName)) return null;
        if (_ports.TryGetValue(portName, out var existing) && existing.IsOpen)
            return existing;

        try
        {
            existing?.Dispose();
            var sp = new SerialPort(portName.Trim(), 115200, Parity.None, 8, StopBits.One)
            {
                WriteTimeout = 300,
                DtrEnable = false
            };
            sp.Open();
            _ports[portName] = sp;
            return sp;
        }
        catch
        {
            return null;
        }
    }

    public Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        var sp = EnsureOpen(device.Address);
        if (sp == null)
        {
            device.Connected = false;
            return Task.FromResult(false);
        }

        int leds = Math.Clamp(device.LedCount > 0 ? device.LedCount : 30, 1, 300);
        int countMinusOne = leds - 1;
        byte hi = (byte)((countMinusOne >> 8) & 0xFF);
        byte lo = (byte)(countMinusOne & 0xFF);
        byte chk = (byte)(hi ^ lo ^ 0x55);

        var frame = new byte[6 + leds * 3];
        frame[0] = (byte)'A';
        frame[1] = (byte)'d';
        frame[2] = (byte)'a';
        frame[3] = hi;
        frame[4] = lo;
        frame[5] = chk;

        byte rr = (byte)Math.Clamp(r, 0, 255);
        byte gg = (byte)Math.Clamp(g, 0, 255);
        byte bb = (byte)Math.Clamp(b, 0, 255);
        for (int i = 0; i < leds; i++)
        {
            int off = 6 + i * 3;
            frame[off] = rr;
            frame[off + 1] = gg;
            frame[off + 2] = bb;
        }

        try
        {
            lock (sp)
            {
                sp.Write(frame, 0, frame.Length);
            }
            device.Connected = true;
            return Task.FromResult(true);
        }
        catch
        {
            device.Connected = false;
            try { sp.Dispose(); } catch { }
            _ports.TryRemove(device.Address, out _);
            return Task.FromResult(false);
        }
    }

    public Task<bool> SendPowerAsync(UniversalLightDevice device, bool on) =>
        SendColorAsync(device, on ? 236 : 0, on ? 169 : 0, on ? 70 : 0, force: true);

    public void Dispose()
    {
        foreach (var sp in _ports.Values)
        {
            try { sp.Close(); sp.Dispose(); } catch { }
        }
        _ports.Clear();
    }
}
