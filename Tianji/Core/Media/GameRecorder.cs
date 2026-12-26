using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Tianji.Core.Media;

/// <summary>
/// 对局录屏默认关闭，开启后可在对局结束时导出视频。
///
/// 设计目标：不拖游戏帧、不吃内存、不占盘。
///   截取：GDI 从屏幕 StretchBlt 一块区域（天机主窗 + 贴边的播报 / 本阵点兵浮窗）直接缩进一张固定大小的 DIB，
///         一帧一次拷贝，不经过 System.Drawing.Bitmap，不分配托管内存。
///   编码：Media Foundation SinkWriter → H.264，<b>只用显卡硬件编码</b>（MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS）；
///         没有硬件编码器就不录（<see cref="Probe"/>），不退回 CPU 软编，免得把游戏拖卡。
///   参数：帧率 24/30/60、画质 流畅 / 高清 / 原画（<see cref="Preset"/>）。码控优先用「按质量」：画面静止时码率很低；
///         显卡不支持按质量就退回平均码率（流畅 24 帧 1 Mbps ≈ 每 10 分钟 75 MB，这是上限）。
///   写盘：边编边写，内存只有一帧 DIB（720p ≈ 3.5 MB）；容器优先用分片 MP4（中途崩溃已录部分仍能播），系统不支持退回普通 MP4。
///
/// 线程：自己一条后台线程（MTA），Start 后按 24 帧节拍截图，Stop 后 Finalize，完了触发 <see cref="Finished"/>（后台线程上）。
/// 截取区域 / 暂停由 UI 线程通过 <see cref="SetRegion"/> / <see cref="Paused"/> 更新（GameForm 1 秒心跳里刷）。
/// 已知限制：屏幕截取 = 盖在游戏上面的别的窗口也会被录进去；主窗最小化时暂停（视频停在最后一帧）。
/// </summary>
public sealed unsafe class GameRecorder
{
    /// <summary>一档录屏设置：帧率、输出最大尺寸、平均码率（上限）、按质量码控时的质量 0~100。</summary>
    public readonly record struct VideoPreset(int Fps, int MaxW, int MaxH, uint BitRate, uint Quality);

    public static readonly int[] FpsChoices = { 24, 30, 60 };
    public static readonly string[] QualityNames = { "流畅", "高清", "原画" };

    /// <summary>画质 0 流畅 720p / 1 高清 1080p / 2 原画（不缩放，最大 1440p）；码率随帧率加。</summary>
    public static VideoPreset Preset(int quality, int fps)
    {
        fps = FpsChoices.Contains(fps) ? fps : 24;
        double k = fps switch { 30 => 1.2, 60 => 1.8, _ => 1.0 };
        return Math.Clamp(quality, 0, 2) switch
        {
            1 => new VideoPreset(fps, 1920, 1080, (uint)(2_500_000 * k), 70),
            2 => new VideoPreset(fps, 2560, 1440, (uint)(5_000_000 * k), 80),
            _ => new VideoPreset(fps, 1280, 720, (uint)(1_000_000 * k), 60),
        };
    }

    public VideoPreset Settings { get; }
    private int Fps => Settings.Fps;

    public string FilePath { get; }
    private long _limitBytes;
    internal long LimitBytes { get => Interlocked.Read(ref _limitBytes); set => Interlocked.Exchange(ref _limitBytes, value); }
    public bool StoppedAtLimit { get; private set; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>录了多久（按写进去的最后一帧算）。</summary>
    public TimeSpan Duration { get; private set; }
    public int Frames { get; private set; }
    /// <summary>失败原因（null = 正常）。</summary>
    public string? Error { get; private set; }
    /// <summary>截图太慢，已从高质量缩放降成快速缩放。</summary>
    public bool Downgraded { get; private set; }
    /// <summary>主窗最小化等：暂停截图（不写帧）。</summary>
    public volatile bool Paused;
    /// <summary>录完（成功或失败）触发，在后台线程上。</summary>
    public event Action<GameRecorder>? Finished;

    private readonly object _gate = new();
    private Rectangle _region;
    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _thread;

    /// <param name="region">屏幕坐标的截取区域；输出尺寸按它开始时的宽高比定下来（之后区域变了按比例缩放 + 黑边）。</param>
    public GameRecorder(string filePath, Rectangle region, VideoPreset settings, long limitBytes)
    {
        FilePath = filePath;
        _limitBytes = limitBytes;
        _region = region;
        Settings = settings;
        double s = Math.Min(1.0, Math.Min(settings.MaxW / (double)Math.Max(1, region.Width), settings.MaxH / (double)Math.Max(1, region.Height)));
        Width = Math.Max(64, (int)(region.Width * s) & ~1);     // H.264 要偶数
        Height = Math.Max(64, (int)(region.Height * s) & ~1);
    }

    public void SetRegion(Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        lock (_gate) _region = r;
    }

    private Rectangle Region { get { lock (_gate) return _region; } }

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "GameRecorder", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>通知停止；Finalize 在录制线程上做，完了触发 Finished。</summary>
    public void Stop() => _stop.Set();

    public bool Running => _thread is { IsAlive: true };

    // ───────────────────────────── 录制线程 ─────────────────────────────

    private void Run()
    {
        IntPtr writer = IntPtr.Zero, screenDc = IntPtr.Zero, memDc = IntPtr.Zero, dib = IntPtr.Zero, oldBmp = IntPtr.Zero;
        bool mfUp = false;
        try
        {
            Check(MF.MFStartup(MF.MF_VERSION, 0), "MFStartup");
            mfUp = true;
            uint stream;
            try { writer = CreateWriter(FilePath, Width, Height, Settings, fragmented: true, out stream); }      // 分片 MP4：崩了也能播已录部分
            catch { writer = CreateWriter(FilePath, Width, Height, Settings, fragmented: false, out stream); }  // 老系统不支持分片 → 普通 MP4

            // 输出 DIB：自上而下 32 位（BITMAPINFOHEADER.biHeight 取负），像素指针直接给编码器拷
            screenDc = Gdi.GetDC(IntPtr.Zero);
            memDc = Gdi.CreateCompatibleDC(screenDc);
            var bi = new Gdi.BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(Gdi.BITMAPINFOHEADER), biWidth = Width, biHeight = -Height, biPlanes = 1, biBitCount = 32,
            };
            dib = Gdi.CreateDIBSection(memDc, ref bi, 0, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection 失败");
            oldBmp = Gdi.SelectObject(memDc, dib);
            Gdi.SetStretchBltMode(memDc, Gdi.HALFTONE);   // 缩小时字不糊（计数助手要看得清）
            Gdi.SetBrushOrgEx(memDc, 0, 0, IntPtr.Zero);

            int frameBytes = Width * Height * 4;
            long Tick = 10_000_000L / Fps;                // 100ns
            var clock = Stopwatch.StartNew();
            long next = 0;     // 下一帧的序号
            long lastWritten = -1;
            long lastSizeCheck = 0;
            var output = new FileInfo(FilePath);
            double grabMs = 0;
            bool halftone = true;
            while (!_stop.IsSet)
            {
                long dueMs = next * 1000 / Fps;
                long waitMs = dueMs - clock.ElapsedMilliseconds;
                if (waitMs > 0 && _stop.Wait((int)waitMs)) break;
                long idx = clock.ElapsedMilliseconds * Fps / 1000;   // 截图慢了就跳帧，时间轴始终跟真实时间走
                if (idx <= lastWritten) { next = lastWritten + 1; continue; }   // 等待提前醒：时间戳必须严格递增
                next = idx + 1;
                if (Paused) continue;

                if (clock.ElapsedMilliseconds - lastSizeCheck >= 1000)
                {
                    lastSizeCheck = clock.ElapsedMilliseconds;
                    output.Refresh();
                    // 给编码器封尾留出余量，整局过长时尽量留下一份能直接看的视频。
                    long limit = LimitBytes;
                    if (output.Exists && output.Length >= limit - Math.Min(limit / 10, 4L * 1024 * 1024))
                    {
                        StoppedAtLimit = true;
                        break;
                    }
                }
                long t0 = Stopwatch.GetTimestamp();
                Grab(screenDc, memDc);
                // HALFTONE 缩放字清楚但吃 CPU；平均一帧超过帧间隔的一半（慢机器 / 大窗口 / 60 帧）就降成 COLORONCOLOR，保游戏不保画质
                grabMs = grabMs * 0.9 + Stopwatch.GetElapsedTime(t0).TotalMilliseconds * 0.1;
                if (halftone && Frames > Fps && grabMs > 500.0 / Fps)
                {
                    halftone = false;
                    Gdi.SetStretchBltMode(memDc, Gdi.COLORONCOLOR);
                    Downgraded = true;
                }
                WriteFrame(writer, stream, bits, frameBytes, idx * Tick, Tick);
                lastWritten = idx;
                Frames++;
            }
            if (lastWritten >= 0) Duration = TimeSpan.FromTicks((lastWritten + 1) * Tick);
            Check(Vt.Call0(writer, Vt.SinkWriter_Finalize), "Finalize");
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            if (oldBmp != IntPtr.Zero) Gdi.SelectObject(memDc, oldBmp);
            if (dib != IntPtr.Zero) Gdi.DeleteObject(dib);
            if (memDc != IntPtr.Zero) Gdi.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) Gdi.ReleaseDC(IntPtr.Zero, screenDc);
            if (writer != IntPtr.Zero) Marshal.Release(writer);
            if (mfUp) MF.MFShutdown();
        }
        if (Frames == 0 && Error is null) Error = "没有录到画面";
        try { Finished?.Invoke(this); } catch { }
    }

    private void Grab(IntPtr screenDc, IntPtr memDc)
    {
        var r = Region;
        // 区域宽高比变了（窗口拉伸 / 浮窗收起）：等比缩进固定画布，其余涂黑
        double s = Math.Min(Width / (double)r.Width, Height / (double)r.Height);
        int w = Math.Max(1, (int)(r.Width * s)), h = Math.Max(1, (int)(r.Height * s));
        int x = (Width - w) / 2, y = (Height - h) / 2;
        if (w != Width || h != Height) Gdi.PatBlt(memDc, 0, 0, Width, Height, Gdi.BLACKNESS);
        // CAPTUREBLT：分层窗口（播报 / 浮窗）也录进去
        Gdi.StretchBlt(memDc, x, y, w, h, screenDc, r.X, r.Y, r.Width, r.Height, Gdi.SRCCOPY | Gdi.CAPTUREBLT);
    }

    private static void WriteFrame(IntPtr writer, uint stream, IntPtr bits, int frameBytes, long time, long duration)
    {
        IntPtr buf = IntPtr.Zero, sample = IntPtr.Zero;
        try
        {
            Check(MF.MFCreateMemoryBuffer((uint)frameBytes, out buf), "MFCreateMemoryBuffer");
            Check(Vt.Lock(buf, out var dst), "Lock");
            Buffer.MemoryCopy((void*)bits, (void*)dst, frameBytes, frameBytes);
            Vt.Call0(buf, Vt.Buffer_Unlock);
            Check(Vt.CallU32(buf, Vt.Buffer_SetCurrentLength, (uint)frameBytes), "SetCurrentLength");
            Check(MF.MFCreateSample(out sample), "MFCreateSample");
            Check(Vt.CallPtr(sample, Vt.Sample_AddBuffer, buf), "AddBuffer");
            Check(Vt.CallI64(sample, Vt.Sample_SetSampleTime, time), "SetSampleTime");
            Check(Vt.CallI64(sample, Vt.Sample_SetSampleDuration, duration), "SetSampleDuration");
            Check(Vt.CallU32Ptr(writer, Vt.SinkWriter_WriteSample, stream, sample), "WriteSample");
        }
        finally
        {
            if (sample != IntPtr.Zero) Marshal.Release(sample);
            if (buf != IntPtr.Zero) Marshal.Release(buf);
        }
    }

    private static IntPtr CreateWriter(string path, int w, int h, VideoPreset p, bool fragmented, out uint stream)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        IntPtr writer = OpenWriter(path, fragmented);
        IntPtr outType = IntPtr.Zero, inType = IntPtr.Zero;
        try
        {
            Check(MF.MFCreateMediaType(out outType), "MFCreateMediaType");
            SetGuid(outType, MF.MF_MT_MAJOR_TYPE, MF.MFMediaType_Video);
            SetGuid(outType, MF.MF_MT_SUBTYPE, MF.MFVideoFormat_H264);
            SetU32(outType, MF.MF_MT_AVG_BITRATE, p.BitRate);
            SetU32(outType, MF.MF_MT_INTERLACE_MODE, 2);   // 逐行
            SetU64(outType, MF.MF_MT_FRAME_SIZE, Pack(w, h));
            SetU64(outType, MF.MF_MT_FRAME_RATE, Pack(p.Fps, 1));
            SetU64(outType, MF.MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
            Check(Vt.AddStream(writer, outType, out stream), "AddStream");

            Check(MF.MFCreateMediaType(out inType), "MFCreateMediaType");
            SetGuid(inType, MF.MF_MT_MAJOR_TYPE, MF.MFMediaType_Video);
            SetGuid(inType, MF.MF_MT_SUBTYPE, MF.MFVideoFormat_RGB32);
            SetU32(inType, MF.MF_MT_INTERLACE_MODE, 2);
            SetU32(inType, MF.MF_MT_DEFAULT_STRIDE, (uint)(w * 4));   // 正 stride = 自上而下，和 DIB 一致（不然视频上下颠倒）
            SetU64(inType, MF.MF_MT_FRAME_SIZE, Pack(w, h));
            SetU64(inType, MF.MF_MT_FRAME_RATE, Pack(p.Fps, 1));
            SetU64(inType, MF.MF_MT_PIXEL_ASPECT_RATIO, Pack(1, 1));
            // 码控：先试「按质量」（静止画面几乎不占码率），编码器不认就去掉参数、退回平均码率
            IntPtr enc = IntPtr.Zero;
            int hr;
            try
            {
                Check(MF.MFCreateAttributes(out enc, 2), "MFCreateAttributes");
                SetU32(enc, MF.CODECAPI_AVEncCommonRateControlMode, 3);   // eAVEncCommonRateControlMode_Quality
                SetU32(enc, MF.CODECAPI_AVEncCommonQuality, p.Quality);
                hr = Vt.SetInputMediaType(writer, stream, inType, enc);
            }
            finally { if (enc != IntPtr.Zero) Marshal.Release(enc); }
            if (hr < 0) hr = Vt.SetInputMediaType(writer, stream, inType, IntPtr.Zero);
            Check(hr, "SetInputMediaType（显卡编码器不接受这个尺寸 / 格式）");
            Check(Vt.Call0(writer, Vt.SinkWriter_BeginWriting), "BeginWriting");
            return writer;
        }
        catch
        {
            Marshal.Release(writer);
            throw;
        }
        finally
        {
            if (outType != IntPtr.Zero) Marshal.Release(outType);
            if (inType != IntPtr.Zero) Marshal.Release(inType);
        }
    }

    private static IntPtr OpenWriter(string path, bool fragmented)
    {
        IntPtr attrs = IntPtr.Zero;
        try
        {
            Check(MF.MFCreateAttributes(out attrs, 3), "MFCreateAttributes");
            SetU32(attrs, MF.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            SetGuid(attrs, MF.MF_TRANSCODE_CONTAINERTYPE, fragmented ? MF.MFTranscodeContainerType_FMPEG4 : MF.MFTranscodeContainerType_MPEG4);
            try { File.Delete(path); } catch { }
            Check(MF.MFCreateSinkWriterFromURL(path, IntPtr.Zero, attrs, out var writer), "MFCreateSinkWriterFromURL");
            return writer;
        }
        finally
        {
            if (attrs != IntPtr.Zero) Marshal.Release(attrs);
        }
    }

    // ───────────────────────────── 探测 / 清理 ─────────────────────────────

    /// <summary>这台电脑有没有显卡 H.264 硬件编码器（没有就不开录屏）。返回 null = 有；否则是原因。</summary>
    public static string? Probe()
    {
        bool mfUp = false;
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return "需要 Windows 10 及以上";
            Check(MF.MFStartup(MF.MF_VERSION, 0), "MFStartup");
            mfUp = true;
            var info = new MF.MFT_REGISTER_TYPE_INFO { guidMajorType = MF.MFMediaType_Video, guidSubtype = MF.MFVideoFormat_H264 };
            int hr = MF.MFTEnumEx(MF.MFT_CATEGORY_VIDEO_ENCODER, MF.MFT_ENUM_FLAG_HARDWARE | MF.MFT_ENUM_FLAG_SORTANDFILTER, IntPtr.Zero, ref info,
                out var arr, out var count);
            if (hr < 0) return $"查询显卡编码器失败（0x{hr:X8}）";
            for (int i = 0; i < count; i++) Marshal.Release(Marshal.ReadIntPtr(arr, i * IntPtr.Size));
            if (arr != IntPtr.Zero) Marshal.FreeCoTaskMem(arr);
            return count > 0 ? null : "没有找到显卡硬件编码器（为了不拖慢游戏，不用 CPU 录）";
        }
        catch (Exception ex) { return ex.Message; }
        finally { if (mfUp) MF.MFShutdown(); }
    }

    // ───────────────────────────── 互操作 ─────────────────────────────

    private static ulong Pack(int hi, int lo) => ((ulong)(uint)hi << 32) | (uint)lo;

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"{what} 失败（0x{hr:X8}）");
    }

    private static void SetGuid(IntPtr attrs, Guid key, Guid value) => Check(Vt.SetGuid(attrs, key, value), "SetGUID");
    private static void SetU32(IntPtr attrs, Guid key, uint value) => Check(Vt.SetU32(attrs, key, value), "SetUINT32");
    private static void SetU64(IntPtr attrs, Guid key, ulong value) => Check(Vt.SetU64(attrs, key, value), "SetUINT64");

    /// <summary>
    /// 直接按 vtable 槽位调 MF 的 COM 接口（不声明整套 ComImport 接口，省掉几百行）。槽位号对照 mfobjects.h / mfreadwrite.h：
    /// IUnknown 0-2；IMFAttributes 3-32（SetUINT32=21, SetUINT64=22, SetGUID=24）；
    /// IMFSample 继承 IMFAttributes：SetSampleTime=36, SetSampleDuration=38, AddBuffer=42；
    /// IMFMediaBuffer：Lock=3, Unlock=4, SetCurrentLength=6；
    /// IMFSinkWriter：AddStream=3, SetInputMediaType=4, BeginWriting=5, WriteSample=6, Finalize=11。
    /// </summary>
    private static class Vt
    {
        public const int Attr_SetUINT32 = 21, Attr_SetUINT64 = 22, Attr_SetGUID = 24;
        public const int Sample_SetSampleTime = 36, Sample_SetSampleDuration = 38, Sample_AddBuffer = 42;
        public const int Buffer_Lock = 3, Buffer_Unlock = 4, Buffer_SetCurrentLength = 6;
        public const int SinkWriter_AddStream = 3, SinkWriter_SetInputMediaType = 4, SinkWriter_BeginWriting = 5,
            SinkWriter_WriteSample = 6, SinkWriter_Finalize = 11;

        private static IntPtr Slot(IntPtr obj, int i) => (*(IntPtr**)obj)[i];

        public static int Call0(IntPtr o, int slot) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(o, slot))(o);
        public static int CallU32(IntPtr o, int slot, uint a) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(o, slot))(o, a);
        public static int CallI64(IntPtr o, int slot, long a) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(o, slot))(o, a);
        public static int CallPtr(IntPtr o, int slot, IntPtr a) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(o, slot))(o, a);
        public static int CallU32Ptr(IntPtr o, int slot, uint a, IntPtr b) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(o, slot))(o, a, b);

        public static int SetU32(IntPtr o, Guid key, uint v) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(o, Attr_SetUINT32))(o, &key, v);
        public static int SetU64(IntPtr o, Guid key, ulong v) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(o, Attr_SetUINT64))(o, &key, v);
        public static int SetGuid(IntPtr o, Guid key, Guid v) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(o, Attr_SetGUID))(o, &key, &v);

        public static int Lock(IntPtr buf, out IntPtr data)
        {
            IntPtr p; uint max, cur;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, uint*, uint*, int>)Slot(buf, Buffer_Lock))(buf, &p, &max, &cur);
            data = p;
            return hr;
        }

        public static int AddStream(IntPtr w, IntPtr type, out uint index)
        {
            uint i;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(w, SinkWriter_AddStream))(w, type, &i);
            index = i;
            return hr;
        }

        public static int SetInputMediaType(IntPtr w, uint stream, IntPtr type, IntPtr encodingParams) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(w, SinkWriter_SetInputMediaType))(w, stream, type, encodingParams);
    }

    private static class MF
    {
        public const uint MF_VERSION = 0x00020070;
        public const uint MFT_ENUM_FLAG_HARDWARE = 0x04, MFT_ENUM_FLAG_SORTANDFILTER = 0x40;

        public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
        public static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00AA00389B71");
        public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
        public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        public static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        public static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
        public static readonly Guid MF_TRANSCODE_CONTAINERTYPE = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
        public static readonly Guid MFTranscodeContainerType_MPEG4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
        public static readonly Guid MFTranscodeContainerType_FMPEG4 = new("9ba876f1-419f-4b77-a1e0-35959d9d4004");
        public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
        public static readonly Guid CODECAPI_AVEncCommonQuality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");
        public static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");

        [StructLayout(LayoutKind.Sequential)]
        public struct MFT_REGISTER_TYPE_INFO { public Guid guidMajorType; public Guid guidSubtype; }

        [DllImport("mfplat.dll")] public static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] public static extern int MFShutdown();
        [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(out IntPtr attrs, uint initialSize);
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfplat.dll")] public static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);
        [DllImport("mfplat.dll")] public static extern int MFCreateSample(out IntPtr sample);
        [DllImport("mfplat.dll")]
        public static extern int MFTEnumEx(Guid category, uint flags, IntPtr inputType, ref MFT_REGISTER_TYPE_INFO outputType,
            out IntPtr activates, out uint count);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        public static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);
    }

    private static class Gdi
    {
        public const int HALFTONE = 4, COLORONCOLOR = 3;
        public const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000, BLACKNESS = 0x00000042;

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
            public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter;
            public uint biClrUsed; public uint biClrImportant;
        }

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] public static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] public static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] public static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint rop);
        [DllImport("gdi32.dll")]
        public static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    }
}
