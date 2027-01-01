using System.Runtime.InteropServices;

namespace KromNod.Services;

/// <summary>
/// DXGI Desktop Duplication ile seçili ekranı yakalar ve GPU'da mip zinciriyle küçültür; CPU'ya yalnızca
/// ~160×90'lık kare iner. Tek iş parçacığından kullanılır. Görüntü diske yazılmaz, hiçbir yere gönderilmez.
/// </summary>
internal sealed unsafe class DesktopDuplicator : IDisposable
{
    public enum FrameResult { Frame, NoChange, Lost }
    public delegate void FrameHandler(ReadOnlySpan<byte> bgra, int width, int height, int stride, int rotation);

    private const int WaitTimeout = unchecked((int)0x887A0027);
    private const uint FormatBgra8 = 87;
    private const int MaxSampleWidth = 192;

    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, Misc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DuplDesc
    {
        public uint Width, Height, RefreshNum, RefreshDen, Format, Scanline, Scaling;
        public int Rotation, InSystemMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedMasked, PointerX, PointerY, PointerVisible;
        public uint MetadataSize, PointerShapeSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mapped { public byte* Data; public uint RowPitch, DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc
    {
        public fixed char Name[32];
        public int Left, Top, Right, Bottom, Attached, Rotation;
        public IntPtr Monitor;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(Guid* iid, void** factory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(void* adapter, int driverType, IntPtr software, uint flags, void* levels, uint levelCount, uint sdk, void** device, int* level, void** context);

    private void* _device, _context, _dupl, _mipTex, _mipView, _staging;
    private int _rotation, _width, _height, _mip;
    private bool _hasFrame;

    /// <summary>Windows, korumalı (DRM) bir görüntüyü son karede siyaha boyadı mı?</summary>
    public bool ProtectedMasked { get; private set; }

    private DesktopDuplicator() { }

    private static void* Vt(void* obj, int slot) => (*(void***)obj)[slot];

    private static void Release(ref void* obj)
    {
        if (obj == null) return;
        ((delegate* unmanaged[Stdcall]<void*, uint>)Vt(obj, 2))(obj);
        obj = null;
    }

    private static void* Query(void* obj, Guid iid)
    {
        void* result = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Vt(obj, 0))(obj, &iid, &result);
        return hr >= 0 ? result : null;
    }

    /// <summary>Ekran bulunamazsa ya da sürücü yakalamaya izin vermezse null döner.</summary>
    public static DesktopDuplicator? TryCreate(string deviceName)
    {
        void* factory = null;
        var iid = IidFactory1;
        if (CreateDXGIFactory1(&iid, &factory) < 0) return null;
        try
        {
            for (uint ai = 0; ; ai++)
            {
                void* adapter = null;
                if (((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Vt(factory, 7))(factory, ai, &adapter) < 0) return null;
                try
                {
                    for (uint oi = 0; ; oi++)
                    {
                        void* output = null;
                        if (((delegate* unmanaged[Stdcall]<void*, uint, void**, int>)Vt(adapter, 7))(adapter, oi, &output) < 0) break;
                        try
                        {
                            OutputDesc desc;
                            if (((delegate* unmanaged[Stdcall]<void*, OutputDesc*, int>)Vt(output, 7))(output, &desc) < 0) continue;
                            if (!string.Equals(new string(desc.Name), deviceName, StringComparison.OrdinalIgnoreCase)) continue;

                            var dup = new DesktopDuplicator();
                            if (dup.Init(adapter, output)) return dup;
                            dup.Dispose();
                            return null;
                        }
                        finally { Release(ref output); }
                    }
                }
                finally { Release(ref adapter); }
            }
        }
        finally { Release(ref factory); }
    }

    private bool Init(void* adapter, void* output)
    {
        void* device = null, context = null, dupl = null;
        int level;
        // DRIVER_TYPE_UNKNOWN (0): adaptör açıkça veriliyor. 0x20 = BGRA_SUPPORT, 7 = D3D11_SDK_VERSION.
        if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, null, 0, 7, &device, &level, &context) < 0) return false;
        _device = device;
        _context = context;

        void* output1 = Query(output, IidOutput1);
        if (output1 == null) return false;
        int hr = ((delegate* unmanaged[Stdcall]<void*, void*, void**, int>)Vt(output1, 22))(output1, _device, &dupl);
        Release(ref output1);
        if (hr < 0) return false;
        _dupl = dupl;

        DuplDesc desc;
        ((delegate* unmanaged[Stdcall]<void*, DuplDesc*, void>)Vt(_dupl, 7))(_dupl, &desc);
        if (desc.Format != FormatBgra8) return false;
        _rotation = desc.Rotation;
        while ((desc.Width >> _mip) > MaxSampleWidth) _mip++;
        _width = (int)Math.Max(1, desc.Width >> _mip);
        _height = (int)Math.Max(1, desc.Height >> _mip);

        // RENDER_TARGET | SHADER_RESOURCE + GENERATE_MIPS
        _mipTex = CreateTexture(new Texture2DDesc
        {
            Width = desc.Width, Height = desc.Height, MipLevels = (uint)_mip + 1, ArraySize = 1, Format = FormatBgra8,
            SampleCount = 1, BindFlags = 0x28, Misc = 1
        });
        // STAGING + CPU_ACCESS_READ
        _staging = CreateTexture(new Texture2DDesc
        {
            Width = (uint)_width, Height = (uint)_height, MipLevels = 1, ArraySize = 1, Format = FormatBgra8,
            SampleCount = 1, Usage = 3, CpuAccess = 0x20000
        });
        if (_mipTex == null || _staging == null) return false;

        void* view = null;
        if (((delegate* unmanaged[Stdcall]<void*, void*, void*, void**, int>)Vt(_device, 7))(_device, _mipTex, null, &view) < 0) return false;
        _mipView = view;
        return true;
    }

    private void* CreateTexture(Texture2DDesc desc)
    {
        void* tex = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, Texture2DDesc*, void*, void**, int>)Vt(_device, 5))(_device, &desc, null, &tex);
        return hr >= 0 ? tex : null;
    }

    public FrameResult Capture(uint timeoutMs, FrameHandler onFrame)
    {
        FrameInfo info;
        void* resource = null;
        int hr = ((delegate* unmanaged[Stdcall]<void*, uint, FrameInfo*, void**, int>)Vt(_dupl, 8))(_dupl, timeoutMs, &info, &resource);
        if (hr == WaitTimeout) return FrameResult.NoChange;
        if (hr < 0) return FrameResult.Lost;

        if (info.LastPresentTime != 0) ProtectedMasked = info.ProtectedMasked != 0;
        bool copied = false;
        // LastPresentTime == 0: yalnızca fare hareketi, görüntü değişmedi.
        if (info.LastPresentTime != 0 || !_hasFrame)
        {
            void* desktop = Query(resource, IidTexture2D);
            if (desktop != null)
            {
                CopyRegion(_mipTex, desktop, 0);
                ((delegate* unmanaged[Stdcall]<void*, void*, void>)Vt(_context, 54))(_context, _mipView);
                CopyRegion(_staging, _mipTex, (uint)_mip);
                Release(ref desktop);
                copied = true;
            }
        }
        Release(ref resource);
        hr = ((delegate* unmanaged[Stdcall]<void*, int>)Vt(_dupl, 14))(_dupl);
        if (hr < 0) return FrameResult.Lost;
        if (!copied) return FrameResult.NoChange;

        Mapped map;
        hr = ((delegate* unmanaged[Stdcall]<void*, void*, uint, int, uint, Mapped*, int>)Vt(_context, 14))(_context, _staging, 0, 1, 0, &map);
        if (hr < 0) return FrameResult.Lost;
        try
        {
            onFrame(new ReadOnlySpan<byte>(map.Data, (int)map.RowPitch * (_height - 1) + _width * 4), _width, _height, (int)map.RowPitch, _rotation);
            _hasFrame = true;
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<void*, void*, uint, void>)Vt(_context, 15))(_context, _staging, 0);
        }
        return FrameResult.Frame;
    }

    private void CopyRegion(void* dst, void* src, uint srcMip) =>
        ((delegate* unmanaged[Stdcall]<void*, void*, uint, uint, uint, uint, void*, uint, void*, void>)Vt(_context, 46))(_context, dst, 0, 0, 0, 0, src, srcMip, null);

    public void Dispose()
    {
        Release(ref _mipView);
        Release(ref _staging);
        Release(ref _mipTex);
        Release(ref _dupl);
        Release(ref _context);
        Release(ref _device);
    }
}
