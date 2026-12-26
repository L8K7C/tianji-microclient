using System.Runtime.InteropServices;
using Tianji.Core.Combat;
using Tianji.Core.Diag;
using WaitApi = Tianji.Core.Combat.ReceiveWaitWindow.Api;

namespace Tianji.Core.Sniff;

public sealed partial class SocketTap
{
    // M4: Flash imports these wait/message APIs. Observe the calls that actually
    // precede recv; IAT presence alone did not identify the wake path in M3.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint WaitForMultipleObjectsDelegate(uint count, IntPtr handles, int waitAll, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint WaitForSingleObjectDelegate(IntPtr handle, uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint WaitForSingleObjectExDelegate(IntPtr handle, uint timeout, int alertable);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetMessageDelegate(IntPtr message, IntPtr window, uint min, uint max);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PeekMessageDelegate(IntPtr message, IntPtr window, uint min, uint max, uint remove);

    private static WaitForMultipleObjectsDelegate? _waitManyHook;
    private static WaitForSingleObjectDelegate? _waitOneHook;
    private static WaitForSingleObjectExDelegate? _waitOneExHook;
    private static GetMessageDelegate? _getMessageHook;
    private static PeekMessageDelegate? _peekMessageHook;
    private static IntPtr _originalWaitMany, _originalWaitOne, _originalWaitOneEx;
    private static IntPtr _originalGetMessage, _originalPeekMessage;
    private static long[] NewWaitSamples() => ReceiveWakeTrace ? new long[ReceiveWaitWindow.KindCount] : [];
    private readonly long[] _outsideBattleWaitSamples = NewWaitSamples();

    private void ObserveWait(WaitApi api, long began, long result, uint? timeout = null,
        uint? count = null, bool? alertable = null, bool? waitAll = null)
    {
        if (!ClientDiagnostics.Enabled || ReplayActive) return;
        var link = Volatile.Read(ref _link);
        var window = link is null ? null : Volatile.Read(ref link.Idle)?.Waits;
        int thread = Environment.CurrentManagedThreadId;
        long now = Environment.TickCount64;
        long elapsed = api == WaitApi.PeekMessageW ? 0 : now - began;
        window?.Returned(api, thread, now, elapsed, result, count, waitAll);

        // Separate sparse detail for each API. Never charge M3 or the window counters.
        // Skip field arrays, boxing and journal calls on the high-frequency path.
        var samples = link?.WaitSamples ?? _outsideBattleWaitSamples;
        long sample = Interlocked.Increment(ref samples[(int)api]);
        if ((sample & (sample - 1)) != 0) return;
        bool message = api is WaitApi.GetMessageW or WaitApi.PeekMessageW;
        ClientDiagnostics.Record(message ? "receive_wake_message" : "receive_wake_win_wait",
            ClientDiagnostics.Fields(("match", link?.Trace.Match), ("thread", thread),
                ("api", api.ToString()), ("calls", sample), ("result", result),
                ("waitMs", api == WaitApi.PeekMessageW ? (long?)null : elapsed),
                ("count", count), ("timeoutMs", timeout), ("alertable", alertable), ("waitAll", waitAll)));
    }

    private void InstallWakeWaitTrace(IntPtr module)
    {
        var kernel = LoadLibrary("kernel32.dll");
        var user = LoadLibrary("user32.dll");
        _waitManyHook ??= OnWaitForMultipleObjects;
        _waitOneHook ??= OnWaitForSingleObject;
        _waitOneExHook ??= OnWaitForSingleObjectEx;
        _getMessageHook ??= OnGetMessage;
        _peekMessageHook ??= OnPeekMessage;

        bool many = Hook("KERNEL32.dll", kernel, "WaitForMultipleObjects", _waitManyHook, out _originalWaitMany);
        bool one = Hook("KERNEL32.dll", kernel, "WaitForSingleObject", _waitOneHook, out _originalWaitOne);
        bool oneEx = Hook("KERNEL32.dll", kernel, "WaitForSingleObjectEx", _waitOneExHook, out _originalWaitOneEx);
        bool get = Hook("USER32.dll", user, "GetMessageW", _getMessageHook, out _originalGetMessage);
        bool peek = Hook("USER32.dll", user, "PeekMessageW", _peekMessageHook, out _originalPeekMessage);
        ClientDiagnostics.Record("receive_wake_m4_hooks", ClientDiagnostics.Fields(
            ("waitMany", many), ("waitOne", one), ("waitOneEx", oneEx),
            ("getMessage", get), ("peekMessage", peek)));

        bool Hook(string dll, IntPtr library, string name, Delegate callback, out IntPtr original)
        {
            IntPtr address = library == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(library, name);
            return IatHook.HookByAddress(module, dll, address, callback, out original);
        }
    }

    private static uint OnWaitForMultipleObjects(uint count, IntPtr handles, int waitAll, uint timeout)
    {
        long began = Environment.TickCount64;
        uint result = Marshal.GetDelegateForFunctionPointer<WaitForMultipleObjectsDelegate>(_originalWaitMany)(
            count, handles, waitAll, timeout);
        int error = WSAGetLastError();
        try { _current?.ObserveWait(WaitApi.WaitForMultipleObjects, began, result, timeout, count, waitAll: waitAll != 0); }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static uint OnWaitForSingleObject(IntPtr handle, uint timeout)
    {
        long began = Environment.TickCount64;
        uint result = Marshal.GetDelegateForFunctionPointer<WaitForSingleObjectDelegate>(_originalWaitOne)(handle, timeout);
        int error = WSAGetLastError();
        try { _current?.ObserveWait(WaitApi.WaitForSingleObject, began, result, timeout); }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static uint OnWaitForSingleObjectEx(IntPtr handle, uint timeout, int alertable)
    {
        long began = Environment.TickCount64;
        uint result = Marshal.GetDelegateForFunctionPointer<WaitForSingleObjectExDelegate>(_originalWaitOneEx)(
            handle, timeout, alertable);
        int error = WSAGetLastError();
        try { _current?.ObserveWait(WaitApi.WaitForSingleObjectEx, began, result, timeout, alertable: alertable != 0); }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static int OnGetMessage(IntPtr message, IntPtr window, uint min, uint max)
    {
        long began = Environment.TickCount64;
        int result = Marshal.GetDelegateForFunctionPointer<GetMessageDelegate>(_originalGetMessage)(
            message, window, min, max);
        int error = WSAGetLastError();
        try { _current?.ObserveWait(WaitApi.GetMessageW, began, result); }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static int OnPeekMessage(IntPtr message, IntPtr window, uint min, uint max, uint remove)
    {
        int result = Marshal.GetDelegateForFunctionPointer<PeekMessageDelegate>(_originalPeekMessage)(
            message, window, min, max, remove);
        int error = WSAGetLastError();
        try { _current?.ObserveWait(WaitApi.PeekMessageW, 0, result); }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }
}
