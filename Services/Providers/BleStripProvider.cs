using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using KromNod.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace KromNod.Services.Providers;

/// <summary>
/// Universal Windows BLE LED strip provider supporting:
///   - ble_melk    (MELK-OA21 / Magic Lantern 9-byte frame: 7E 07 05 03 RR GG BB 00 EF)
///   - ble_elk     (ELK-BLEDOM 9-byte frame: 7E 00 05 03 RR GG BB 10 EF)
///   - ble_triones (Triones / HappyLighting 7-byte frame: 56 RR GG BB 00 F0 AA)
///   - ble_govee   (Govee BLE 20-byte XOR frame)
/// Uses GattSession.MaintainConnection = true and prioritizes WriteWithoutResponse
/// to minimize radio latency and avoid BLE connection-interval sleep drift.
/// </summary>
public sealed class BleStripProvider : ILightingProvider
{
    private static readonly Guid[] KnownServices =
    {
        new("0000fff0-0000-1000-8000-00805f9b34fb"),
        new("0000ffd5-0000-1000-8000-00805f9b34fb"),
        new("0000ffe0-0000-1000-8000-00805f9b34fb"),
        new("00010203-0405-0607-0809-0a0b0c0d1910")
    };

    private static readonly Guid[] KnownWriteChars =
    {
        new("0000fff3-0000-1000-8000-00805f9b34fb"),
        new("0000ffd9-0000-1000-8000-00805f9b34fb"),
        new("0000ffe1-0000-1000-8000-00805f9b34fb"),
        new("00010203-0405-0607-0809-0a0b0c0d2b11")
    };

    private static readonly string[] NameHints =
    {
        "OA21", "OA10", "MELK", "ELK-", "BLEDOM", "LEDBLE", "TRIONES", "MAGIC", "LOTUS", "GOVEE", "IHOM", "QHM", "BJ_LED", "LED"
    };

    private sealed class Conn
    {
        public ulong Address;
        public BluetoothLEDevice? Device;
        public GattSession? Session;
        public GattDeviceService? Service;
        public GattCharacteristic? WriteChar;
        public bool WriteNoResp;
        public IDisposable? FastLink;
        // Yanıtsız yazma yalnızca Windows'un sırasına girer. Sıranın arkasına konan okuma, şeridin gerçekte
        // ne kadar geride olduğunu gösterir.
        public Task<bool>? Probe;
        public long ProbeStartMs;
        public int ProbeCount;
        public long ProbeTotalMs, ProbeMaxMs, DroppedFrames;
        public bool Connected;
        public int Connecting;
        public DateTime LastAttemptUtc = DateTime.MinValue;
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    private readonly ConcurrentDictionary<string, Conn> _conns = new();
    private readonly ConcurrentDictionary<ulong, DiscoveredBleItem> _discovered = new();
    private readonly ConcurrentDictionary<ulong, BluetoothAddressType> _addrTypes = new();
    private readonly ConcurrentDictionary<ulong, UniversalLightDevice> _wanted = new();
    private BluetoothLEAdvertisementWatcher? _watcher;
    private volatile bool _isScanning;
    private bool _disposed;

    public string ProviderKey => "ble";
    public bool IsScanning => _isScanning;
    public event Action? Changed;
    public event Action<UniversalLightDevice>? DeviceConnected;

    public bool HandlesProtocol(string protocol) =>
        protocol is "ble_melk" or "ble_elk" or "ble_triones" or "ble_govee";

    public bool IsConnected(UniversalLightDevice device) =>
        _conns.TryGetValue(device.Id, out var c) && c.Connected;

    public List<DiscoveredBleItem> GetDiscovered() =>
        _discovered.Values
            .OrderByDescending(d => d.IsLikelyLed)
            .ThenByDescending(d => d.Rssi)
            .ToList();

    public void StartScan(int seconds = 10)
    {
        if (_isScanning || _disposed) return;
        try
        {
            _watcher?.Stop();
            _watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };
            _watcher.Received += OnAdvReceived;
            _watcher.Stopped += (_, _) =>
            {
                _isScanning = false;
                Changed?.Invoke();
            };
            _isScanning = true;
            _watcher.Start();
            Changed?.Invoke();

            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds));
                StopScan();
            });
        }
        catch
        {
            _isScanning = false;
            Changed?.Invoke();
        }
    }

    public void StopScan()
    {
        try
        {
            if (_watcher != null)
            {
                _watcher.Received -= OnAdvReceived;
                if (_watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started)
                    _watcher.Stop();
            }
        }
        catch { }
        _isScanning = false;
        Changed?.Invoke();
    }

    private void OnAdvReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        _addrTypes[args.BluetoothAddress] = args.BluetoothAddressType;

        if (_wanted.TryGetValue(args.BluetoothAddress, out var wantedDev) && !IsConnected(wantedDev))
        {
            _ = ConnectAsync(wantedDev);
        }

        string name = args.Advertisement.LocalName?.Trim() ?? "";
        bool hasKnownSvc = args.Advertisement.ServiceUuids.Any(u => KnownServices.Contains(u));
        bool nameMatch = !string.IsNullOrEmpty(name) &&
                         NameHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrEmpty(name) && !hasKnownSvc) return;

        string suggested = SuggestProtocol(name);
        _discovered.AddOrUpdate(
            args.BluetoothAddress,
            _ => new DiscoveredBleItem
            {
                Address = args.BluetoothAddress,
                Name = string.IsNullOrEmpty(name) ? "BLE LED" : name,
                Rssi = args.RawSignalStrengthInDBm,
                IsLikelyLed = hasKnownSvc || nameMatch,
                SuggestedProtocol = suggested
            },
            (_, ex) =>
            {
                if (!string.IsNullOrEmpty(name))
                {
                    ex.Name = name;
                    ex.SuggestedProtocol = SuggestProtocol(name);
                }
                ex.Rssi = args.RawSignalStrengthInDBm;
                ex.IsLikelyLed = ex.IsLikelyLed || hasKnownSvc || nameMatch;
                return ex;
            });

        Changed?.Invoke();
    }

    private static string SuggestProtocol(string name)
    {
        var u = name.ToUpperInvariant();
        if (u.Contains("OA21") || u.Contains("OA10") || u.Contains("MELK")) return "ble_melk";
        if (u.Contains("TRIONES") || u.Contains("QHM")) return "ble_triones";
        if (u.Contains("GOVEE") || u.Contains("IHOM")) return "ble_govee";
        return "ble_elk";
    }

    public static bool TryParseAddress(string address, out ulong result)
    {
        result = 0;
        if (string.IsNullOrWhiteSpace(address)) return false;
        if (ulong.TryParse(address, out result) && result > 0) return true;
        var hex = address.Replace(":", "").Replace("-", "").Trim();
        if (hex.Length == 12 && ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out result))
            return result > 0;
        return false;
    }

    public async Task<bool> ConnectAsync(UniversalLightDevice device)
    {
        if (_disposed || !TryParseAddress(device.Address, out ulong btAddr))
            return false;

        var conn = _conns.GetOrAdd(device.Id, _ => new Conn());
        if (Interlocked.CompareExchange(ref conn.Connecting, 1, 0) != 0)
            return conn.Connected;

        // Çalışan bağlantı yeniden açılmaz: ikinci GATT oturumu "meşgul" döner ve sağlam şeridi de düşürürdü.
        if (conn.Connected && conn.WriteChar != null)
        {
            Interlocked.Exchange(ref conn.Connecting, 0);
            return true;
        }

        conn.Address = btAddr;
        conn.LastAttemptUtc = DateTime.UtcNow;

        try
        {
            // Kopmuş bağlantının eski GATT tutamacı bırakılmadan servis yeniden açılamaz.
            CleanupConn(conn);

            // Magic Lantern / MELK strips advertise a random (non-public) BLE address and are not cached by Windows after a cold boot until heard by a watcher.
            BluetoothLEDevice? bleDev = null;
            if (_addrTypes.TryGetValue(btAddr, out var knownType))
                bleDev = await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr, knownType);
            bleDev ??= await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr, BluetoothAddressType.Random)
                       ?? await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr, BluetoothAddressType.Public)
                       ?? await BluetoothLEDevice.FromBluetoothAddressAsync(btAddr);
            if (bleDev == null)
            {
                _wanted[btAddr] = device;
                if (!_isScanning) StartScan(12);
                conn.Connected = false;
                device.Connected = false;
                device.StatusNote = "Unreachable"; DiagLog.Write($"BLE {device.Name}: unreachable (warming BLE cache via scan)");
                Changed?.Invoke();
                return false;
            }
            _wanted.TryRemove(btAddr, out _);

            // Keep GATT session actively maintained so Windows BLE stays responsive
            GattSession? session = null;
            try
            {
                session = await GattSession.FromDeviceIdAsync(bleDev.BluetoothDeviceId);
                if (session != null && session.CanMaintainConnection)
                    session.MaintainConnection = true;
            }
            catch { }

            GattDeviceService? targetSvc = null;
            GattCharacteristic? targetChar = null;

            // Fast path: check FFF0 first before enumerating all GATT services
            foreach (var svcUuid in KnownServices)
            {
                var res = await bleDev.GetGattServicesForUuidAsync(svcUuid, BluetoothCacheMode.Uncached);
                if (res.Status == GattCommunicationStatus.Success && res.Services.Count > 0)
                {
                    var svc = res.Services[0];
                    var chars = await svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                    if (chars.Status == GattCommunicationStatus.Success)
                    {
                        var found = chars.Characteristics.FirstOrDefault(c => KnownWriteChars.Contains(c.Uuid))
                                    ?? chars.Characteristics.FirstOrDefault(c =>
                                        c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse) ||
                                        c.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write));
                        if (found != null)
                        {
                            targetSvc = svc;
                            targetChar = found;
                            break;
                        }
                    }
                    svc.Dispose();
                }
            }

            if (targetSvc == null || targetChar == null)
            {
                session?.Dispose();
                bleDev.Dispose();
                conn.Connected = false;
                device.Connected = false;
                device.StatusNote = "No compatible GATT characteristic"; DiagLog.Write($"BLE {device.Name}: no compatible GATT characteristic (busy with another app/phone?)");
                Changed?.Invoke();
                return false;
            }

            conn.Device = bleDev;
            conn.Session = session;
            conn.Service = targetSvc;
            conn.WriteChar = targetChar;
            conn.WriteNoResp = targetChar.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse);
            conn.Probe = null;
            conn.ProbeCount = 0;
            conn.ProbeTotalMs = conn.ProbeMaxMs = conn.DroppedFrames = 0;
            // Windows 11: hızlı bağlantı istenmezse şerit ~70 ms'de bir renk alabiliyor ve kuyruk saniyelerce birikiyor.
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                try { conn.FastLink = bleDev.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized); } catch { }
            }
            conn.Connected = true;
            device.Connected = true;
            device.StatusNote = conn.WriteNoResp ? "Connected (Fast)" : "Connected"; DiagLog.Write($"BLE {device.Name}: connected");

            // Normalize hardware brightness to 100% on connect so mixed MELK/ELK strips match,
            // then notify SyncEngine so the last saved color/effect is pushed immediately.
            if (device.Protocol == "ble_elk") _ = SendBrightnessAsync(device, 100); // MELK kısmasını SyncEngine yönetir
            DeviceConnected?.Invoke(device);

            bleDev.ConnectionStatusChanged += (d, _) =>
            {
                // Yerine yenisi açılmış eski nesnenin geç gelen kopma olayı yeni bağlantıyı düşürmesin.
                if (d.ConnectionStatus == BluetoothConnectionStatus.Disconnected && ReferenceEquals(conn.Device, bleDev))
                {
                    conn.Connected = false;
                    device.Connected = false;
                    device.StatusNote = "Disconnected"; DiagLog.Write($"BLE {device.Name}: disconnected");
                    Changed?.Invoke();
                }
            };

            Changed?.Invoke();
            return true;
        }
        catch
        {
            conn.Connected = false;
            device.Connected = false;
            device.StatusNote = "Connection failed"; DiagLog.Write($"BLE {device.Name}: connection exception");
            Changed?.Invoke();
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref conn.Connecting, 0);
        }
    }

    public void Disconnect(string deviceId)
    {
        if (_conns.TryRemove(deviceId, out var conn))
        {
            conn.Connected = false;
            CleanupConn(conn);
        }
    }

    private static void CleanupConn(Conn conn)
    {
        try { conn.FastLink?.Dispose(); } catch { }
        conn.FastLink = null;
        try { conn.Service?.Dispose(); } catch { }
        try { conn.Session?.Dispose(); } catch { }
        try { conn.Device?.Dispose(); } catch { }
        conn.WriteChar = null;
        conn.Service = null;
        conn.Session = null;
        conn.Device = null;
    }

    private async Task<bool> SendPacketAsync(UniversalLightDevice device, byte[] packet)
    {
        if (!_conns.TryGetValue(device.Id, out var conn) || !conn.Connected || conn.WriteChar == null)
        {
            if (conn == null || (DateTime.UtcNow - conn.LastAttemptUtc).TotalSeconds > 10)
                _ = ConnectAsync(device);
            return false;
        }

        if (!await conn.Gate.WaitAsync(350))
            return false;
        try
        {
            if (!conn.Connected || conn.WriteChar == null) return false;
            var opt = conn.WriteNoResp
                ? GattWriteOption.WriteWithoutResponse
                : GattWriteOption.WriteWithResponse;

            var status = await conn.WriteChar.WriteValueAsync(packet.AsBuffer(), opt).AsTask().WaitAsync(TimeSpan.FromMilliseconds(350));
            if (status != GattCommunicationStatus.Success)
            {
                conn.Connected = false;
                device.Connected = false;
                Changed?.Invoke();
                return false;
            }
            return true;
        }
        catch (TimeoutException)
        {
            // Transient radio stall — drop frame without disconnecting or deadlocking
            return false;
        }
        catch
        {
            conn.Connected = false;
            device.Connected = false;
            Changed?.Invoke();
            return false;
        }
        finally
        {
            conn.Gate.Release();
        }
    }

    public Task<bool> SendBrightnessAsync(UniversalLightDevice device, int percent)
    {
        byte p = (byte)Math.Clamp(percent, 0, 100);
        byte[] cmd = device.Protocol switch
        {
            "ble_melk" => new byte[] { 0x7E, 0x04, 0x01, p, 0xFF, 0xFF, 0xFF, 0x00, 0xEF },
            "ble_elk" => new byte[] { 0x7E, 0x00, 0x01, p, 0xFF, 0xFF, 0x00, 0x00, 0xEF },
            _ => Array.Empty<byte>()
        };
        return cmd.Length > 0 ? SendPacketAsync(device, cmd) : Task.FromResult(true);
    }

    public Task<bool> SendColorAsync(UniversalLightDevice device, int r, int g, int b, bool force = false)
    {
        byte rr = (byte)Math.Clamp(r, 0, 255);
        byte gg = (byte)Math.Clamp(g, 0, 255);
        byte bb = (byte)Math.Clamp(b, 0, 255);

        byte[] cmd = device.Protocol switch
        {
            "ble_melk" => new byte[] { 0x7E, 0x07, 0x05, 0x03, rr, gg, bb, 0x00, 0xEF },
            "ble_elk" => new byte[] { 0x7E, 0x00, 0x05, 0x03, rr, gg, bb, 0x10, 0xEF },
            "ble_triones" => new byte[] { 0x56, rr, gg, bb, 0x00, 0xF0, 0xAA },
            "ble_govee" => BuildGoveeColorPacket(rr, gg, bb),
            _ => new byte[] { 0x7E, 0x07, 0x05, 0x03, rr, gg, bb, 0x00, 0xEF }
        };
        return SendColorPacketAsync(device, cmd);
    }

    /// <summary>Şerit geride kaldıysa eski kareyi sıraya eklemez; SyncEngine bir sonraki karede en güncel rengi yollar.</summary>
    private async Task<bool> SendColorPacketAsync(UniversalLightDevice device, byte[] packet)
    {
        if (!_conns.TryGetValue(device.Id, out var conn) || conn.Probe is not { IsCompleted: false })
        {
            bool ok = await SendPacketAsync(device, packet);
            if (ok && conn is { WriteNoResp: true, WriteChar: { } ch } && ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Read)
                && Environment.TickCount64 - conn.ProbeStartMs > 400)
            {
                conn.ProbeStartMs = Environment.TickCount64;
                conn.Probe = ProbeAsync(device, conn, ch);
            }
            return ok;
        }

        long waiting = Environment.TickCount64 - conn.ProbeStartMs;
        if (waiting is > 140 and < 2500)
        {
            conn.DroppedFrames++;
            return false;
        }
        return await SendPacketAsync(device, packet);
    }

    private static async Task<bool> ProbeAsync(UniversalLightDevice device, Conn conn, GattCharacteristic ch)
    {
        long start = conn.ProbeStartMs;
        try { await ch.ReadValueAsync(BluetoothCacheMode.Uncached); } catch { return false; }
        long ms = Environment.TickCount64 - start;
        conn.ProbeTotalMs += ms;
        conn.ProbeMaxMs = Math.Max(conn.ProbeMaxMs, ms);
        if (++conn.ProbeCount is 20 or 500)
            DiagLog.Write($"BLE {device.Name}: real delay average {conn.ProbeTotalMs / conn.ProbeCount} ms, max {conn.ProbeMaxMs} ms, skipped frames {conn.DroppedFrames}");
        return true;
    }

    public Task<bool> SendPowerAsync(UniversalLightDevice device, bool on)
    {
        byte[] cmd = device.Protocol switch
        {
            "ble_melk" => on
                ? new byte[] { 0x7E, 0x04, 0x04, 0x01, 0xFF, 0xFF, 0xFF, 0x00, 0xEF }
                : new byte[] { 0x7E, 0x04, 0x04, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0xEF },
            "ble_elk" => on
                ? new byte[] { 0x7E, 0x04, 0x04, 0xF0, 0x00, 0x01, 0xFF, 0x00, 0xEF }
                : new byte[] { 0x7E, 0x04, 0x04, 0x00, 0x00, 0x00, 0xFF, 0x00, 0xEF },
            "ble_triones" => on
                ? new byte[] { 0xCC, 0x23, 0x33 }
                : new byte[] { 0xCC, 0x24, 0x33 },
            "ble_govee" => BuildGoveePowerPacket(on),
            _ => on
                ? new byte[] { 0x7E, 0x04, 0x04, 0x01, 0xFF, 0xFF, 0xFF, 0x00, 0xEF }
                : new byte[] { 0x7E, 0x04, 0x04, 0x00, 0xFF, 0xFF, 0xFF, 0x00, 0xEF }
        };
        return SendPacketAsync(device, cmd);
    }

    private static byte[] BuildGoveeColorPacket(byte r, byte g, byte b)
    {
        var p = new byte[20];
        p[0] = 0x33; p[1] = 0x05; p[2] = 0x02;
        p[3] = r; p[4] = g; p[5] = b;
        byte xor = 0;
        for (int i = 0; i < 19; i++) xor ^= p[i];
        p[19] = xor;
        return p;
    }

    private static byte[] BuildGoveePowerPacket(bool on)
    {
        var p = new byte[20];
        p[0] = 0x33; p[1] = 0x01; p[2] = on ? (byte)0x01 : (byte)0x00;
        byte xor = 0;
        for (int i = 0; i < 19; i++) xor ^= p[i];
        p[19] = xor;
        return p;
    }

    public void Dispose()
    {
        _disposed = true;
        StopScan();
        foreach (var c in _conns.Values) CleanupConn(c);
        _conns.Clear();
    }
}
