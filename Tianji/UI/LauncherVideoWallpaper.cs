using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Tianji.Core.Diag;

namespace Tianji.UI;

/// <summary>只解码视频轨，后台读帧，启动器在现有 GDI+ 背景层绘制。</summary>
internal sealed unsafe class LauncherVideoWallpaper : IDisposable
{
    private const uint VideoStream = 0xfffffffc;
    private const uint AllStreams = 0xfffffffe;
    private const uint StreamError = 1, EndOfStream = 2, MediaTypeChanged = 0x20;
    private const int MaxFramesPerSecond = 60;
    private const long FrameIntervalTicks = TimeSpan.TicksPerSecond / MaxFramesPerSecond;
    // 槽位按 Windows SDK 的 mfreadwrite.h 和 mfobjects.h 排列。
    private const int SetStreamSelection = 4, GetNativeMediaType = 5, GetCurrentMediaType = 6, SetCurrentMediaType = 7,
        SetCurrentPosition = 8, ReadSample = 9;
    private const int GetUInt32 = 7, GetUInt64 = 8, SetUInt32 = 21, SetUInt64 = 22, SetAttributeGuid = 24;
    private const int ConvertToContiguousBuffer = 41, BufferLock = 3, BufferUnlock = 4, Lock2DSize = 10;
    private static readonly Guid VideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid AdvancedVideoProcessing = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MediaBuffer2D = new("33ae5ea6-4316-436f-8ddd-d73d22f829ec");
    private readonly object _gate = new();
    private Bitmap? _frame;
    private bool _visible = true;
    private bool _disposed;
    private volatile bool _failed;
    public bool Failed => _failed;
    public event Action? Updated;

    public LauncherVideoWallpaper(string path)
    {
        var thread = new Thread(() => Decode(path)) { IsBackground = true, Name = "LauncherWallpaper", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    public void SetVisible(bool visible)
    {
        lock (_gate)
        {
            if (_visible == visible) return;
            _visible = visible;
            Monitor.PulseAll(_gate);
        }
    }

    public bool Draw(Graphics graphics, int width, int height)
    {
        lock (_gate)
        {
            if (_frame is null || Failed) return false;
            var interpolation = graphics.InterpolationMode;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            try { LauncherWallpaper.DrawCover(graphics, _frame, width, height); }
            finally { graphics.InterpolationMode = interpolation; }
            return true;
        }
    }

    private bool WaitUntilVisible(Stopwatch clock, long dueTicks, nint timer)
    {
        while (true)
        {
            long delay;
            lock (_gate)
            {
                if (_disposed) return false;
                if (!_visible)
                {
                    clock.Stop();
                    Monitor.Wait(_gate);
                    clock.Start();
                    continue;
                }
                delay = dueTicks - clock.Elapsed.Ticks;
                if (delay <= 0) return true;
                if (timer == 0)
                {
                    long delayMs = (delay - 1) / TimeSpan.TicksPerMillisecond + 1;
                    Monitor.Wait(_gate, (int)Math.Min(delayMs, int.MaxValue));
                    continue;
                }
            }
            // 单独给视频线程计时，最长等一帧就重新检查最小化或关闭。
            long relativeDue = -Math.Min(delay, FrameIntervalTicks);
            if (SetWaitableTimer(timer, ref relativeDue, 0, 0, 0, false)) WaitForSingleObject(timer, 32);
            else Thread.Sleep(1);
        }
    }

    private void Decode(string path)
    {
        nint reader = 0, timer = 0;
        bool comStarted = false, started = false;
        try
        {
            Check(CoInitializeEx(0, 0)); // COINIT_MULTITHREADED
            comStarted = true;
            Check(MFStartup(0x00020070, 0));
            started = true;
            try { reader = OpenReader(path, resize: true); }
            catch (COMException) { reader = OpenReader(path, resize: false); }
            var format = ReadFormat(reader);
            var read = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Slot(reader, ReadSample);
            timer = CreateWaitableTimerExW(0, 0, 2, 0x00100002); // HIGH_RESOLUTION，SYNCHRONIZE | TIMER_MODIFY_STATE
            var clock = new Stopwatch();
            long? first = null;
            long last = 0, lastSlot = -1;
            while (WaitUntilVisible(clock, 0, timer))
            {
                nint sample = 0;
                try
                {
                    uint flags;
                    long timestamp;
                    Check(read(reader, VideoStream, 0, null, &flags, &timestamp, &sample));
                    if ((flags & StreamError) != 0) throw new InvalidDataException("视频流无法读取。");
                    if ((flags & EndOfStream) != 0)
                    {
                        if (first is null) throw new InvalidDataException("视频没有可播放的画面。");
                        if (!WaitUntilVisible(clock, Math.Max(last + FrameIntervalTicks, timestamp - first.Value), timer)) break;
                        var timeFormat = Guid.Empty;
                        var start = new PropVariant { Type = 20 }; // VT_I8，位置 0
                        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, PropVariant*, int>)Slot(reader, SetCurrentPosition))(reader, &timeFormat, &start));
                        clock.Reset();
                        first = null;
                        last = 0;
                        lastSlot = -1;
                        continue;
                    }
                    if ((flags & MediaTypeChanged) != 0) format = ReadFormat(reader);
                    if (sample == 0) continue;
                    if (first is null) { first = timestamp; clock.Restart(); }
                    long due = timestamp - first.Value;
                    // 允许封装时间戳在 60 帧边界前有少量舍入误差。
                    long slot = (due + TimeSpan.TicksPerMillisecond / 10) * MaxFramesPerSecond / TimeSpan.TicksPerSecond;
                    if (due < 0 || slot <= lastSlot) continue;
                    if (!WaitUntilVisible(clock, due, timer)) break;
                    CopyFrame(sample, format.Width, format.Height, format.Stride);
                    last = due;
                    lastSlot = slot;
                    Updated?.Invoke();
                }
                finally { Release(sample); }
            }
        }
        catch (Exception ex) when (LauncherForm.IsBackgroundError(ex)
            || ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            ClientDiagnostics.RecordException(ex, "launcher_wallpaper_video", fatal: false);
            _failed = true;
            Updated?.Invoke();
        }
        finally
        {
            if (timer != 0) CloseHandle(timer);
            Release(reader);
            if (started) MFShutdown();
            if (comStarted) CoUninitialize();
        }
    }

    private static nint OpenReader(string path, bool resize)
    {
        nint attributes = 0, reader = 0, output = 0;
        try
        {
            Check(MFCreateAttributes(out attributes, 1));
            var key = resize ? AdvancedVideoProcessing : VideoProcessing;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(attributes, SetUInt32))(attributes, &key, 1));
            Check(MFCreateSourceReaderFromURL(path, attributes, out reader));
            var select = (delegate* unmanaged[Stdcall]<nint, uint, int, int>)Slot(reader, SetStreamSelection);
            Check(select(reader, AllStreams, 0));
            Check(select(reader, VideoStream, 1));
            Check(MFCreateMediaType(out output));
            SetGuid(output, MajorType, Video);
            SetGuid(output, Subtype, Rgb32);
            if (resize) SetBackgroundFrameSize(reader, output);
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Slot(reader, SetCurrentMediaType))(reader, VideoStream, 0, output));
            nint opened = reader;
            reader = 0;
            return opened;
        }
        finally
        {
            Release(output);
            Release(reader);
            Release(attributes);
        }
    }

    private static void SetBackgroundFrameSize(nint reader, nint output)
    {
        nint nativeType = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Slot(reader, GetNativeMediaType))(reader, VideoStream, 0, &nativeType));
            var (width, height) = ReadFrameSize(nativeType);
            if (width <= 1920 && height <= 1080) return;

            // 4K 原尺寸转 RGB 会拖慢启动器。先等比缩小，再把像素交给 GDI+。
            double scale = Math.Min(1280d / width, 1080d / height);
            uint w = Math.Max(2u, (uint)(width * scale) & ~1u);
            uint h = Math.Max(2u, (uint)(height * scale) & ~1u);
            ulong size = ((ulong)w << 32) | h;
            var key = FrameSize;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Slot(output, SetUInt64))(output, &key, size));
        }
        finally { Release(nativeType); }
    }

    private static (int Width, int Height) ReadFrameSize(nint type)
    {
        var key = FrameSize;
        ulong packed;
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Slot(type, GetUInt64))(type, &key, &packed));
        int width = (int)(packed >> 32), height = (int)(packed & uint.MaxValue);
        if (width is <= 0 or > 4096 || height is <= 0 or > 4096 || (long)width * height > 4096L * 2160)
            throw new InvalidDataException("视频尺寸过大。");
        return (width, height);
    }

    private static (int Width, int Height, int Stride) ReadFormat(nint reader)
    {
        nint type = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(reader, GetCurrentMediaType))(reader, VideoStream, &type));
            var (width, height) = ReadFrameSize(type);
            var key = DefaultStride;
            uint stride;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(type, GetUInt32))(type, &key, &stride) >= 0)
                return (width, height, (int)stride);
            return (width, height, -width * 4); // RGB32 的默认 DIB 布局是自下而上。
        }
        finally { Release(type); }
    }

    private void CopyFrame(nint sample, int width, int height, int stride)
    {
        nint buffer = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(sample, ConvertToContiguousBuffer))(sample, &buffer));
            if (TryCopySurface(buffer, width, height)) return;
            byte* source;
            uint length;
            Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(buffer, BufferLock))(buffer, &source, null, &length));
            try
            {
                int rowBytes = width * 4;
                long pitch = Math.Abs((long)stride);
                if (pitch < rowBytes || pitch * (height - 1) + rowBytes > length || source == null)
                    throw new InvalidDataException("视频帧大小与媒体格式不匹配。");
                if (stride < 0) source += pitch * (height - 1);
                CopyRows(source, width, height, stride);
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, int>)Slot(buffer, BufferUnlock))(buffer); }
        }
        finally { Release(buffer); }
    }

    private bool TryCopySurface(nint buffer, int width, int height)
    {
        var iid = MediaBuffer2D;
        if (Marshal.QueryInterface(buffer, ref iid, out nint surface) < 0) return false;
        try
        {
            byte* top, start;
            int stride;
            uint length;
            var lockRead = (delegate* unmanaged[Stdcall]<nint, uint, byte**, int*, byte**, uint*, int>)Slot(surface, Lock2DSize);
            if (lockRead(surface, 1, &top, &stride, &start, &length) < 0) return false;
            try
            {
                // 2D 缓冲区直接给出画面顶行，不能按媒体类型的默认行距再翻转一次。
                long first = top - start;
                long last = first + (long)(height - 1) * stride;
                if (top == null || start == null || Math.Abs((long)stride) < width * 4
                    || Math.Min(first, last) < 0 || Math.Max(first, last) + width * 4 > length)
                    throw new InvalidDataException("视频帧大小与媒体格式不匹配。");
                CopyRows(top, width, height, stride);
                return true;
            }
            finally { ((delegate* unmanaged[Stdcall]<nint, int>)Slot(surface, BufferUnlock))(surface); }
        }
        finally { Release(surface); }
    }

    private void CopyRows(byte* source, int width, int height, int stride)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_frame?.Width != width || _frame.Height != height)
            {
                _frame?.Dispose();
                _frame = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            }
            int rowBytes = width * 4;
            var bits = _frame.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < height; y++)
                    Buffer.MemoryCopy(source + (long)y * stride, (byte*)bits.Scan0 + y * bits.Stride, rowBytes, rowBytes);
            }
            finally { _frame.UnlockBits(bits); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _frame?.Dispose();
            _frame = null;
            Monitor.PulseAll(_gate);
        }
    }

    private static nint Slot(nint target, int index) => (*(nint**)target)[index];
    private static void Check(int hr)
    {
        if (hr < 0) throw new COMException("无法读取视频画面。", hr);
    }
    private static void Release(nint value) { if (value != 0) Marshal.Release(value); }
    private static void SetGuid(nint type, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(type, SetAttributeGuid))(type, &key, &value));

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant { [FieldOffset(0)] public ushort Type; }

    [DllImport("ole32.dll", ExactSpelling = true)] private static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll", ExactSpelling = true)] private static extern void CoUninitialize();
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint desiredAccess);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool SetWaitableTimer(nint timer, ref long dueTime, int period, nint callback, nint context, bool resume);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool CloseHandle(nint handle);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateAttributes(out nint attributes, uint capacity);
    [DllImport("mfplat.dll", ExactSpelling = true)] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(string path, nint attributes, out nint reader);
}
