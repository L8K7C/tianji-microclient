using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Tianji.Core.Diag;

namespace Tianji.Core.Sniff;

public sealed partial class SocketTap
{
    // M3 is observational. Install these IAT hooks only in a diagnostic process.
    private static readonly bool ReceiveWakeTrace =
        Environment.GetEnvironmentVariable("TIANJI_RECV_WAKE_TRACE") == "1";

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int WSAEventSelectDelegate(IntPtr socket, IntPtr eventHandle, int networkEvents);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint WSAWaitForMultipleEventsDelegate(uint count, IntPtr events, int waitAll,
        uint timeout, int alertable);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int WSAEnumNetworkEventsDelegate(IntPtr socket, IntPtr eventHandle, IntPtr networkEvents);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SelectDelegate(int ignored, IntPtr readSet, IntPtr writeSet, IntPtr exceptSet,
        IntPtr timeout);

    private static WSAEventSelectDelegate? _eventSelectHook;
    private static WSAWaitForMultipleEventsDelegate? _eventWaitHook;
    private static WSAEnumNetworkEventsDelegate? _eventEnumHook;
    private static SelectDelegate? _selectHook;
    private static IntPtr _originalEventSelect, _originalEventWait, _originalEventEnum, _originalSelect;
    private static readonly ConcurrentDictionary<IntPtr, IntPtr> WakeEventSockets = new();
    private long _wakeTraceSamples;

    private void InstallWakeModelTrace(IntPtr module, IntPtr ws2)
    {
        if (!ReceiveWakeTrace || module == IntPtr.Zero || ws2 == IntPtr.Zero) return;
        _eventSelectHook ??= OnWSAEventSelect;
        _eventWaitHook ??= OnWSAWaitForMultipleEvents;
        _eventEnumHook ??= OnWSAEnumNetworkEvents;
        _selectHook ??= OnSelect;
        bool eventSelect = HookWake("WSAEventSelect", _eventSelectHook, out _originalEventSelect);
        bool eventWait = HookWake("WSAWaitForMultipleEvents", _eventWaitHook, out _originalEventWait);
        bool eventEnum = HookWake("WSAEnumNetworkEvents", _eventEnumHook, out _originalEventEnum);
        bool select = HookWake("select", _selectHook, out _originalSelect);
        ClientDiagnostics.Record("receive_wake_hooks", ClientDiagnostics.Fields(
            ("eventSelect", eventSelect), ("eventWait", eventWait),
            ("eventEnum", eventEnum), ("select", select)));
        InstallWakeWaitTrace(module);

        bool HookWake(string name, Delegate callback, out IntPtr original)
        {
            IntPtr address = GetProcAddress(ws2, name);
            return IatHook.HookByAddress(module, "WS2_32.dll", address, callback, out original);
        }
    }

    private void RecordWake(string kind, params (string Key, object? Value)[] fields)
    {
        if (!ClientDiagnostics.Enabled || ReplayActive) return;
        long sample = Interlocked.Increment(ref _wakeTraceSamples);
        if (sample > 128 && (sample > 4096 || sample % 32 != 0)) return;
        var values = new (string Key, object? Value)[fields.Length + 2];
        values[0] = ("sample", sample);
        values[1] = ("thread", Environment.CurrentManagedThreadId);
        fields.CopyTo(values, 2);
        ClientDiagnostics.Record(kind, ClientDiagnostics.Fields(values));
    }

    private static int OnWSAEventSelect(IntPtr socket, IntPtr eventHandle, int networkEvents)
    {
        int result = Marshal.GetDelegateForFunctionPointer<WSAEventSelectDelegate>(_originalEventSelect)(
            socket, eventHandle, networkEvents);
        int error = WSAGetLastError();
        try
        {
            if (result == 0 && eventHandle != IntPtr.Zero)
            {
                if (networkEvents == 0) WakeEventSockets.TryRemove(eventHandle, out _);
                else WakeEventSockets[eventHandle] = socket;
            }
            var cur = _current;
            cur?.RecordWake("receive_wake_event_select",
                ("result", result), ("events", networkEvents),
                ("battleSocket", socket != IntPtr.Zero && socket == cur._battleSocket));
        }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static uint OnWSAWaitForMultipleEvents(uint count, IntPtr events, int waitAll,
        uint timeout, int alertable)
    {
        var cur = _current;
        bool includesBattle = false;
        try
        {
            if (cur is not null && cur._battleSocket != IntPtr.Zero && events != IntPtr.Zero && count <= 64)
            {
                for (int i = 0; i < count; i++)
                {
                    IntPtr handle = Marshal.ReadIntPtr(events, i * IntPtr.Size);
                    if (WakeEventSockets.TryGetValue(handle, out IntPtr socket) && socket == cur._battleSocket)
                    { includesBattle = true; break; }
                }
            }
        }
        catch { }
        long began = Environment.TickCount64;
        uint result = Marshal.GetDelegateForFunctionPointer<WSAWaitForMultipleEventsDelegate>(_originalEventWait)(
            count, events, waitAll, timeout, alertable);
        int error = WSAGetLastError();
        try
        {
            cur?.RecordWake("receive_wake_event_wait",
                ("result", result), ("waitMs", Environment.TickCount64 - began),
                ("count", count), ("timeoutMs", timeout), ("waitAll", waitAll != 0),
                ("alertable", alertable != 0), ("includesBattle", includesBattle));
        }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static int OnWSAEnumNetworkEvents(IntPtr socket, IntPtr eventHandle, IntPtr networkEvents)
    {
        int result = Marshal.GetDelegateForFunctionPointer<WSAEnumNetworkEventsDelegate>(_originalEventEnum)(
            socket, eventHandle, networkEvents);
        int error = WSAGetLastError();
        try
        {
            var cur = _current;
            int bits = result == 0 && networkEvents != IntPtr.Zero ? Marshal.ReadInt32(networkEvents) : 0;
            cur?.RecordWake("receive_wake_event_enum",
                ("result", result), ("events", bits), ("readReady", (bits & 1) != 0),
                ("battleSocket", socket != IntPtr.Zero && socket == cur._battleSocket),
                ("eventMapped", WakeEventSockets.TryGetValue(eventHandle, out IntPtr mapped) && mapped == socket));
        }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static int OnSelect(int ignored, IntPtr readSet, IntPtr writeSet, IntPtr exceptSet, IntPtr timeout)
    {
        var cur = _current;
        bool readsBattle = cur is not null && ContainsSocket(readSet, cur._battleSocket);
        long began = Environment.TickCount64;
        int result = Marshal.GetDelegateForFunctionPointer<SelectDelegate>(_originalSelect)(
            ignored, readSet, writeSet, exceptSet, timeout);
        int error = WSAGetLastError();
        try
        {
            if (readsBattle)
                cur?.RecordWake("receive_wake_select",
                    ("result", result), ("waitMs", Environment.TickCount64 - began),
                    ("battleReadReady", result > 0 && ContainsSocket(readSet, cur._battleSocket)));
        }
        catch { }
        finally { WSASetLastError(error); }
        return result;
    }

    private static bool ContainsSocket(IntPtr set, IntPtr socket)
    {
        if (set == IntPtr.Zero || socket == IntPtr.Zero) return false;
        try
        {
            int count = Marshal.ReadInt32(set);
            if (count < 0 || count > 64) return false;
            int firstSocket = IntPtr.Size == 8 ? 8 : 4; // fd_set pads fd_count before 64-bit SOCKETs.
            for (int i = 0; i < count; i++)
                if (Marshal.ReadIntPtr(set, firstSocket + i * IntPtr.Size) == socket) return true;
        }
        catch { }
        return false;
    }
}
