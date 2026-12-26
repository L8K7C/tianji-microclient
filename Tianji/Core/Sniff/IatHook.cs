using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Tianji.Core.Sniff;

/// <summary>
/// 进程内 IAT 钩子：只改指定模块（Flash OCX）的导入表，不动 exe 自己和别的模块。
/// </summary>
internal static class IatHook
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

    private const uint PageReadWrite = 0x04;

    /// <summary>把 module 里 dllName!funcName 的 IAT 槽换成 replacement，原函数指针放进 original。</summary>
    public static bool Hook(IntPtr moduleBase, string dllName, string funcName, Delegate replacement, out IntPtr original)
    {
        original = IntPtr.Zero;
        if (moduleBase == IntPtr.Zero) return false;

        try
        {
            var dos = moduleBase;
            if (Marshal.ReadInt16(dos) != 0x5A4D) return false;
            var nt = moduleBase + Marshal.ReadInt32(dos + 0x3C);
            if (Marshal.ReadInt32(nt) != 0x00004550) return false;
            var opt = nt + 24;
            var magic = Marshal.ReadInt16(opt);
            var is64 = magic == 0x20B;
            var dataDir = opt + (is64 ? 112 : 96);
            var importRva = Marshal.ReadInt32(dataDir + 8);      // DataDirectory[1] = Import
            if (importRva == 0) return false;

            var desc = moduleBase + importRva;
            for (int i = 0; i < 256; i++, desc += 20)
            {
                var oftRva = Marshal.ReadInt32(desc + 0);
                var nameRva = Marshal.ReadInt32(desc + 12);
                var firstThunk = Marshal.ReadInt32(desc + 16);
                if (nameRva == 0 || firstThunk == 0) break;

                var dll = Marshal.PtrToStringAnsi(moduleBase + nameRva) ?? "";
                if (!dll.Equals(dllName, StringComparison.OrdinalIgnoreCase)) continue;

                // 名字在 OriginalFirstThunk，地址槽在 FirstThunk（模块被 bound 时两者不同）
                var names = moduleBase + (oftRva != 0 ? oftRva : firstThunk);
                var slot = moduleBase + firstThunk;
                for (int j = 0; j < 4096; j++, names += is64 ? 8 : 4, slot += is64 ? 8 : 4)
                {
                    var nameEntry = is64 ? Marshal.ReadInt64(names) : Marshal.ReadInt32(names);
                    if (nameEntry == 0) break;
                    var byName = (long)nameEntry & (is64 ? 0x7FFFFFFFFFFFFFFFL : 0x7FFFFFFFL);
                    if (byName == nameEntry) continue;                 // 序号导入
                    var fnName = Marshal.PtrToStringAnsi(moduleBase + (IntPtr)byName + 2) ?? "";
                    if (!fnName.Equals(funcName, StringComparison.Ordinal)) continue;

                    var entry = is64 ? Marshal.ReadInt64(slot) : Marshal.ReadInt32(slot);
                    if (!VirtualProtect(slot, (UIntPtr)(is64 ? 8 : 4), PageReadWrite, out var old)) return false;
                    if (is64) Marshal.WriteInt64(slot, Marshal.GetFunctionPointerForDelegate(replacement).ToInt64());
                    else Marshal.WriteInt32(slot, Marshal.GetFunctionPointerForDelegate(replacement).ToInt32());
                    VirtualProtect(slot, (UIntPtr)(is64 ? 8 : 4), old, out _);
                    return true;
                }
            }
        }
        catch (Exception ex) { Debug.WriteLine("iat hook: " + ex.Message); }
        return false;
    }

    /// <summary>按目标函数地址钩：不关心是名字导入还是序号导入，谁的槽指向 recv/WSARecv 就换谁。</summary>
    public static bool HookByAddress(IntPtr moduleBase, string dllName, IntPtr targetProc, Delegate replacement, out IntPtr original)
    {
        original = IntPtr.Zero;
        if (moduleBase == IntPtr.Zero || targetProc == IntPtr.Zero) return false;
        try
        {
            var nt = moduleBase + Marshal.ReadInt32(moduleBase + 0x3C);
            var opt = nt + 24;
            var is64 = Marshal.ReadInt16(opt) == 0x20B;
            var importRva = Marshal.ReadInt32(opt + (is64 ? 112 : 96) + 8);
            if (importRva == 0) return false;

            var desc = moduleBase + importRva;
            for (int i = 0; i < 256; i++, desc += 20)
            {
                var nameRva = Marshal.ReadInt32(desc + 12);
                var firstThunk = Marshal.ReadInt32(desc + 16);
                if (nameRva == 0) break;
                var dll = Marshal.PtrToStringAnsi(moduleBase + nameRva) ?? "";
                if (!dll.Equals(dllName, StringComparison.OrdinalIgnoreCase)) continue;

                var slot = moduleBase + firstThunk;
                for (int j = 0; j < 4096; j++, slot += is64 ? 8 : 4)
                {
                    var entry = is64 ? Marshal.ReadInt64(slot) : Marshal.ReadInt32(slot);
                    if (entry == 0) break;
                    if ((IntPtr)entry != targetProc) continue;

                    original = (IntPtr)entry;
                    if (!VirtualProtect(slot, (UIntPtr)(is64 ? 8 : 4), PageReadWrite, out var old)) return false;
                    if (is64) Marshal.WriteInt64(slot, Marshal.GetFunctionPointerForDelegate(replacement).ToInt64());
                    else Marshal.WriteInt32(slot, Marshal.GetFunctionPointerForDelegate(replacement).ToInt32());
                    VirtualProtect(slot, (UIntPtr)(is64 ? 8 : 4), old, out _);
                    return true;
                }
            }
        }
        catch (Exception ex) { Debug.WriteLine("iat addr: " + ex.Message); }
        return false;
    }

    /// <summary>按序号钩（Flash 的 ws2_32 导入大量是序号导入：16=recv, 19=send, 4=connect）。</summary>
    public static bool HookOrdinal(IntPtr moduleBase, string dllName, int ordinal, Delegate replacement, out IntPtr original)
    {
        original = IntPtr.Zero;
        if (moduleBase == IntPtr.Zero) return false;
        try
        {
            var nt = moduleBase + Marshal.ReadInt32(moduleBase + 0x3C);
            var opt = nt + 24;
            var is64 = Marshal.ReadInt16(opt) == 0x20B;
            var importRva = Marshal.ReadInt32(opt + (is64 ? 112 : 96) + 8);
            if (importRva == 0) return false;

            var desc = moduleBase + importRva;
            for (int i = 0; i < 256; i++, desc += 20)
            {
                var oftRva = Marshal.ReadInt32(desc + 0);
                var nameRva = Marshal.ReadInt32(desc + 12);
                var firstThunk = Marshal.ReadInt32(desc + 16);
                if (nameRva == 0) break;
                var dll = Marshal.PtrToStringAnsi(moduleBase + nameRva) ?? "";
                if (!dll.Equals(dllName, StringComparison.OrdinalIgnoreCase)) continue;

                var names = moduleBase + (oftRva != 0 ? oftRva : firstThunk);
                var slot = moduleBase + firstThunk;
                for (int j = 0; j < 4096; j++, names += is64 ? 8 : 4, slot += is64 ? 8 : 4)
                {
                    var nameEntry = is64 ? Marshal.ReadInt64(names) : Marshal.ReadInt32(names);
                    if (nameEntry == 0) break;
                    var flagged = (ulong)nameEntry;
                    var isOrdinal = is64 ? (flagged & 0x8000000000000000UL) != 0 : (flagged & 0x80000000UL) != 0;
                    if (!isOrdinal) continue;
                    if ((int)(nameEntry & 0xFFFF) != ordinal) continue;

                    var entry = is64 ? Marshal.ReadInt64(slot) : Marshal.ReadInt32(slot);
                    original = is64 ? (IntPtr)entry : (IntPtr)(int)entry;
                    if (!VirtualProtect(slot, (UIntPtr)(is64 ? 8 : 4), PageReadWrite, out var old)) return false;
                    if (is64) Marshal.WriteInt64(slot, Marshal.GetFunctionPointerForDelegate(replacement).ToInt64());
                    else Marshal.WriteInt32(slot, Marshal.GetFunctionPointerForDelegate(replacement).ToInt32());
                    VirtualProtect(slot, (UIntPtr)(is64 ? 8 : 4), old, out _);
                    return true;
                }
            }
        }
        catch (Exception ex) { Debug.WriteLine("iat ordinal: " + ex.Message); }
        return false;
    }

    /// <summary>诊断：把 WS2_32 描述符的原始字段和前几个名字字节打出来。</summary>
    public static List<string> DumpWs2(IntPtr moduleBase)
    {
        var lines = new List<string>();
        try
        {
            var nt = moduleBase + Marshal.ReadInt32(moduleBase + 0x3C);
            var opt = nt + 24;
            var is64 = Marshal.ReadInt16(opt) == 0x20B;
            var importRva = Marshal.ReadInt32(opt + (is64 ? 112 : 96) + 8);
            lines.Add("base=0x" + moduleBase.ToInt64().ToString("X") + " importRva=0x" + importRva.ToString("X") + " is64=" + is64);
            var desc = moduleBase + importRva;
            for (int i = 0; i < 64; i++, desc += 20)
            {
                var oft = Marshal.ReadInt32(desc + 0);
                var nameRva = Marshal.ReadInt32(desc + 12);
                var ft = Marshal.ReadInt32(desc + 16);
                if (nameRva == 0) break;
                var dll = Marshal.PtrToStringAnsi(moduleBase + nameRva) ?? "";
                if (!dll.StartsWith("WS2_32", StringComparison.OrdinalIgnoreCase)) continue;
                lines.Add("desc oft=0x" + oft.ToString("X") + " name=0x" + nameRva.ToString("X") + " ft=0x" + ft.ToString("X"));
                var thunk = moduleBase + oft;
                for (int j = 0; j < 6; j++, thunk += 8)
                {
                    var v = Marshal.ReadInt64(thunk);
                    var s = "";
                    if ((v & 0x7FFFFFFFFFFFFFFFL) != (long)v)
                        s = "(ord)";
                    else
                    {
                        var p = moduleBase + (IntPtr)v;
                        var raw = new byte[24];
                        Marshal.Copy(p, raw, 0, 24);
                        s = "bytes=" + Convert.ToHexString(raw) + " str=" + new string(raw.Skip(2).Take(20).Select(b => b >= 32 && b < 127 ? (char)b : '.').ToArray());
                    }
                    lines.Add("  [" + j + "] 0x" + v.ToString("X") + " " + s);
                }
                break;
            }
        }
        catch (Exception ex) { lines.Add("err " + ex.Message); }
        return lines;
    }

    /// <summary>诊断：列出模块的普通导入表（dll -> 函数名）。</summary>
    public static List<string> ListImports(IntPtr moduleBase)
    {
        var list = new List<string>();
        try
        {
            var dos = moduleBase;
            var nt = moduleBase + Marshal.ReadInt32(dos + 0x3C);
            var opt = nt + 24;
            var is64 = Marshal.ReadInt16(opt) == 0x20B;
            var dataDir = opt + (is64 ? 112 : 96);
            var importRva = Marshal.ReadInt32(dataDir + 8);
            var desc = moduleBase + importRva;
            for (int i = 0; i < 128; i++, desc += 20)
            {
                var oftRva = Marshal.ReadInt32(desc + 0);
                var nameRva = Marshal.ReadInt32(desc + 12);
                var firstThunk = Marshal.ReadInt32(desc + 16);
                if (nameRva == 0) break;
                var dll = Marshal.PtrToStringAnsi(moduleBase + nameRva) ?? "";
                var names = new List<string>();
                var thunk = moduleBase + (oftRva != 0 ? oftRva : firstThunk);
                for (int j = 0; j < 64; j++, thunk += is64 ? 8 : 4)
                {
                    var entry = is64 ? Marshal.ReadInt64(thunk) : Marshal.ReadInt32(thunk);
                    if (entry == 0) break;
                    var byName = (long)entry & (is64 ? 0x7FFFFFFFFFFFFFFFL : 0x7FFFFFFFL);
                    if (byName == entry) { names.Add("#" + entry); continue; }
                    names.Add(Marshal.PtrToStringAnsi(moduleBase + (IntPtr)byName + 2) ?? "?");
                }
                list.Add(dll + ": " + string.Join(",", names));
            }
        }
        catch (Exception ex) { list.Add("err " + ex.Message); }
        return list;
    }

    /// <summary>当前进程里加载的 Flash OCX 基址（可能还没加载）。</summary>
    public static IntPtr FindFlashModule(out string name)
    {
        name = "";
        try
        {
            foreach (ProcessModule m in Process.GetCurrentProcess().Modules)
            {
                var n = m.ModuleName;
                if (n.StartsWith("Flash", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".ocx", StringComparison.OrdinalIgnoreCase))
                {
                    name = n;
                    return m.BaseAddress;
                }
            }
            var direct = GetModuleHandle("Flash64_34_0_0_325.ocx");
            if (direct != IntPtr.Zero) { name = "Flash64_34_0_0_325.ocx"; return direct; }
        }
        catch { }
        return IntPtr.Zero;
    }
}
