using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Tianji.Core.Combat;
using Tianji.Core.Sniff;

namespace Tianji.Core.Net;

/// <summary>
/// 只读观察，不替换网络响应内容。
/// </summary>
public static class WinInetTap
{
    private const int INTERNET_OPTION_URL = 34;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool InternetReadFileDelegate(IntPtr hFile, IntPtr lpBuffer, int dwNumberOfBytesToRead, out int lpdwNumberOfBytesRead);

    [DllImport("wininet.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool InternetQueryOptionW(IntPtr hInternet, int dwOption, IntPtr lpBuffer, ref int lpdwBufferLength);

    private static InternetReadFileDelegate? _readHook;
    private static IntPtr _origRead;
    private static readonly HashSet<IntPtr> _seen = new();
    private static readonly object _lock = new();
    private static string _logPath = Path.Combine(Path.GetTempPath(), "mx_wininet.log");
    private static readonly object _bloodLock = new();
    private static readonly Dictionary<IntPtr, (BloodGiftChange Change, MemoryStream Data)> _bloodReads = new();
    private static readonly HashSet<IntPtr> _bloodIgnored = new();
    private static volatile Action<BloodGiftChange>? _bloodObserver;
    private static InternetReadFileDelegate? _bloodReadHook;
    private static IntPtr _bloodOriginal;

    internal static bool SetBloodGiftObserver(Action<BloodGiftChange>? observer)
    {
        lock (_bloodLock)
        {
            _bloodObserver = observer;
            _bloodReads.Clear();
            _bloodIgnored.Clear();
        }
        if (observer is null) return false;
        if (_bloodOriginal == IntPtr.Zero)
        {
            try
            {
                var urlmon = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
                    .FirstOrDefault(m => m.ModuleName.Equals("urlmon.dll", StringComparison.OrdinalIgnoreCase));
                var api = GetProcAddress(LoadLibrary("wininet.dll"), "InternetReadFile");
                _bloodReadHook ??= OnBloodRead;
                if (urlmon is not null && api != IntPtr.Zero &&
                    !IatHook.HookByAddress(urlmon.BaseAddress, "WININET.dll", api, _bloodReadHook, out _bloodOriginal))
                    _bloodOriginal = IntPtr.Zero;
            }
            catch { }
        }
        return _bloodOriginal != IntPtr.Zero || Hooked || WinHttpHooked;
    }

    private static bool OnBloodRead(IntPtr request, IntPtr buffer, int size, out int read)
    {
        var ok = Marshal.GetDelegateForFunctionPointer<InternetReadFileDelegate>(_bloodOriginal)(request, buffer, size, out read);
        if (ok) ObserveBloodRead(request, buffer, read, winHttp: false);
        return ok;
    }

    private static void ObserveBloodRead(IntPtr request, IntPtr buffer, int read, bool winHttp)
    {
        if (_bloodObserver is null) return;
        try
        {
            BloodGiftChange? accepted = null;
            lock (_bloodLock)
            {
                if (_bloodObserver is null) return;
                if (_bloodIgnored.Contains(request))
                {
                    if (read == 0) _bloodIgnored.Remove(request);
                    return;
                }
                if (!_bloodReads.TryGetValue(request, out var pending))
                {
                    string url = winHttp ? WinHttpUrlOf(request, INTERNET_OPTION_URL) : UrlOf(request);
                    if (BloodGiftWire.ReadChange(url) is not { } change)
                    {
                        if (_bloodIgnored.Count < 8192) _bloodIgnored.Add(request);
                        return;
                    }
                    pending = (change, new MemoryStream());
                    _bloodReads[request] = pending;
                }
                if (read > 0 && buffer != IntPtr.Zero && pending.Data.Length + read <= 16_384)
                {
                    var chunk = new byte[read];
                    Marshal.Copy(buffer, chunk, 0, read);
                    pending.Data.Write(chunk);
                    try
                    {
                        var doc = XDocument.Parse(Encoding.UTF8.GetString(pending.Data.GetBuffer(), 0, (int)pending.Data.Length));
                        if (BloodGiftWire.Accepted(doc)) accepted = pending.Change;
                    }
                    catch (System.Xml.XmlException) { return; }  // XML 可能还没读完
                }
                _bloodReads.Remove(request);
                if (read > 0) _bloodIgnored.Add(request);
            }
            if (accepted is { } value) _bloodObserver?.Invoke(value);
        }
        catch { } // 观察器失败时，响应仍原样交给游戏。
    }

    public static bool Hooked { get; private set; }
    public static bool WinHttpHooked { get; private set; }
    private static System.Threading.Timer? _retry;
    private static int _tries;

    /// <summary>Flash 是运行时解析 wininet/winhttp，加载后再反复尝试挂钩。</summary>
    public static void BeginRetry()
    {
        if (_retry is not null) return;
        Log("retry start");
        _retry = new System.Threading.Timer(_ => TryAll(), null, 1200, 1500);
    }

    private static void TryAll()
    {
        if (Hooked && WinHttpHooked) { Stop(); return; }
        if (++_tries > 80) { Stop(); Log("give up, hooked=" + Hooked + " winhttp=" + WinHttpHooked); return; }
        try
        {
            var wininet = LoadLibrary("wininet.dll");
            var p1 = wininet == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(wininet, "InternetReadFile");
            var winhttp = LoadLibrary("winhttp.dll");
            var p2 = winhttp == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(winhttp, "WinHttpReadData");
            _readHook ??= OnRead;
            _winHttpHook ??= OnWinHttpRead;

            ProcessModuleCollection mods;
            try { mods = Process.GetCurrentProcess().Modules; } catch { return; }
            foreach (ProcessModule m in mods)
            {
                IntPtr b;
                try { b = m.BaseAddress; } catch { continue; }
                if (b == IntPtr.Zero) continue;
                if (!Hooked && p1 != IntPtr.Zero)
                {
                    try
                    {
                        if (IatHook.HookByAddress(b, "WININET.dll", p1, _readHook, out _origRead))
                        { Hooked = true; Log("hook inet in " + m.ModuleName); }
                    }
                    catch { }
                }
                if (!WinHttpHooked && p2 != IntPtr.Zero)
                {
                    try
                    {
                        if (IatHook.HookByAddress(b, "WINHTTP.dll", p2, _winHttpHook, out _origWinHttpRead))
                        { WinHttpHooked = true; Log("hook winhttp in " + m.ModuleName); }
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex) { Log("retry ex: " + ex.Message); }
    }

    private static void Stop()
    {
        try { _retry?.Dispose(); } catch { }
        _retry = null;
    }
    public static long Reads;
    public static string LastError { get; private set; } = "";

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)]
    private delegate IntPtr GetProcAddressDelegate(IntPtr hModule, string procName);

    private static GetProcAddressDelegate? _gpaHook;
    private static GetProcAddressDelegate? _gpaOrig;

    /// <summary>钩 GetProcAddress：Flash 运行时解析 InternetReadFile/WinHttpReadData 时换成我们的实现。</summary>
    public static bool HookGetProcAddress()
    {
        try
        {
            var module = IatHook.FindFlashModule(out var modName);
            if (module == IntPtr.Zero) { Log("gpa: no flash"); return false; }
            var k32 = LoadLibrary("kernel32.dll");
            var gpa = GetProcAddress(k32, "GetProcAddress");
            _gpaHook ??= OnGetProcAddress;
            if (gpa == IntPtr.Zero) { Log("gpa: no proc"); return false; }

            bool ok = false;
            try { ok |= IatHook.HookByAddress(module, "KERNEL32.dll", gpa, _gpaHook, out var o1) && StoreGpa(o1); } catch { }
            try { ok |= IatHook.HookByAddress(module, "KERNELBASE.dll", gpa, _gpaHook, out var o2) && StoreGpa(o2); } catch { }
            Log("gpa hook " + modName + " = " + ok);
            return ok;
        }
        catch (Exception ex) { Log("gpa ex: " + ex.Message); return false; }
    }

    private static bool StoreGpa(IntPtr orig)
    {
        if (orig != IntPtr.Zero && _gpaOrig is null)
            _gpaOrig = Marshal.GetDelegateForFunctionPointer<GetProcAddressDelegate>(orig);
        return _gpaOrig is not null;
    }

    private static IntPtr OnGetProcAddress(IntPtr hModule, string procName)
    {
        // 必须先把真实地址问出来存好，否则钩子里转发时调空指针 → 整进程崩（之前就是死在这）。
        IntPtr real = IntPtr.Zero;
        try { real = _gpaOrig?.Invoke(hModule, procName) ?? IntPtr.Zero; } catch { }

        try
        {
            if (procName == "InternetReadFile")
            {
                if (_origRead == IntPtr.Zero && real != IntPtr.Zero) _origRead = real;
                if (_origRead != IntPtr.Zero)
                {
                    _readHook ??= OnRead;
                    Log("resolved InternetReadFile -> hook (orig=0x" + _origRead.ToString("X") + ")");
                    return Marshal.GetFunctionPointerForDelegate(_readHook);
                }
            }
            if (procName == "WinHttpReadData")
            {
                if (_origWinHttpRead == IntPtr.Zero && real != IntPtr.Zero) _origWinHttpRead = real;
                if (_origWinHttpRead != IntPtr.Zero)
                {
                    _winHttpHook ??= OnWinHttpRead;
                    Log("resolved WinHttpReadData -> hook (orig=0x" + _origWinHttpRead.ToString("X") + ")");
                    return Marshal.GetFunctionPointerForDelegate(_winHttpHook);
                }
            }
        }
        catch { }
        return real;
    }

    public static bool TryHook()
    {
        if (Hooked) return true;
        Log("try hook...");
        var module = IatHook.FindFlashModule(out var modName);
        Log("module=" + modName + " handle=0x" + module.ToString("X"));
        if (module == IntPtr.Zero) { LastError = "Flash 未加载"; Log("fail: " + LastError); return false; }
        var wininet = LoadLibrary("wininet.dll");
        if (wininet == IntPtr.Zero) { LastError = "wininet 未加载"; return false; }
        var proc = GetProcAddress(wininet, "InternetReadFile");
        if (proc == IntPtr.Zero) { LastError = "找不到 InternetReadFile"; return false; }

        _readHook ??= OnRead;
        if (!IatHook.HookByAddress(module, "WININET.dll", proc, _readHook, out _origRead))
        {
            LastError = "IAT 里没有 InternetReadFile";
            Log("fail: " + LastError);
            // 退回 WinHTTP 探针
            TryHookWinHttp(module);
            return false;
        }
        Hooked = true;
        Log("# hook installed");
        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool WinHttpReadDelegate(IntPtr hRequest, IntPtr lpBuffer, int dwNumberOfBytesToRead, out int lpdwNumberOfBytesRead);

    [DllImport("winhttp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WinHttpQueryOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, ref int lpdwBufferLength);

    private static WinHttpReadDelegate? _winHttpHook;
    private static IntPtr _origWinHttpRead;

    private static void TryHookWinHttp(IntPtr module)
    {
        try
        {
            var wh = LoadLibrary("winhttp.dll");
            var proc = GetProcAddress(wh, "WinHttpReadData");
            if (proc == IntPtr.Zero) { Log("winhttp: no WinHttpReadData"); return; }
            _winHttpHook ??= OnWinHttpRead;
            if (IatHook.HookByAddress(module, "WINHTTP.dll", proc, _winHttpHook, out _origWinHttpRead))
            { WinHttpHooked = true; Log("winhttp hook ok"); }
            else
                Log("winhttp: IAT 没有 WinHttpReadData");
        }
        catch (Exception ex) { Log("winhttp ex: " + ex.Message); }
    }

    private static bool OnWinHttpRead(IntPtr hRequest, IntPtr lpBuffer, int toRead, out int read)
    {
        var ok = Marshal.GetDelegateForFunctionPointer<WinHttpReadDelegate>(_origWinHttpRead)(hRequest, lpBuffer, toRead, out read);
        try
        {
            bool first;
            lock (_lock) { first = _seen.Add(hRequest); }
            if (first)
            {
                string url = WinHttpUrlOf(hRequest);
                Log("winhttp url: " + (BloodGiftWire.IsEndpoint(url) ? BloodGiftWire.Url : url));
            }
        }
        catch { }
        if (ok) ObserveBloodRead(hRequest, lpBuffer, read, winHttp: true);
        return ok;
    }

    private static string WinHttpUrlOf(IntPtr hRequest, int option = 1)
    {
        try
        {
            int len = 4096;
            var buf = Marshal.AllocHGlobal(len * 2);
            try
            {
                if (WinHttpQueryOption(hRequest, option, buf, ref len))
                    return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        return "?";
    }

    private static bool OnRead(IntPtr hFile, IntPtr lpBuffer, int toRead, out int read)
    {
        read = 0;
        bool first;
        lock (_lock) { first = _seen.Add(hFile); }

        // 第一次见到这个句柄：查 URL，看要不要整个换掉
        if (first)
        {
            Interlocked.Increment(ref Reads);
            var url = UrlOf(hFile);
            Log("url: " + (BloodGiftWire.IsEndpoint(url) ? BloodGiftWire.Url : url));
        }

        var ok = Marshal.GetDelegateForFunctionPointer<InternetReadFileDelegate>(_origRead)(hFile, lpBuffer, toRead, out read);
        if (ok) ObserveBloodRead(hFile, lpBuffer, read, winHttp: false);
        return ok;
    }

    private static string UrlOf(IntPtr hFile)
    {
        try
        {
            int len = 2048;
            var buf = Marshal.AllocHGlobal(len * 2);
            try
            {
                if (InternetQueryOptionW(hFile, INTERNET_OPTION_URL, buf, ref len))
                    return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { }
        return "?";
    }

    private static void Log(string line)
    {
        try { File.AppendAllText(_logPath, DateTime.Now.ToString("HH:mm:ss.fff ") + line + Environment.NewLine); } catch { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr LoadLibrary(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
}
