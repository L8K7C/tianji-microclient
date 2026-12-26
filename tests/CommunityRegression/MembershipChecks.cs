using System.Reflection;
using System.Text.Json;
using Tianji.Core;
using Tianji.Core.Combat;
using Tianji.Core.Sniff;

internal static class MembershipChecks
{
    internal static int Run(Assembly client)
    {
        int count = 0;
        void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); count++; }
        Check(client.GetType("Tianji.Core.Combat.VipRoutineRecovery") is null, "membership setting protocol remains");
        var cfg = JsonSerializer.Deserialize<AppConfig>("{\"VipImitation\":true,\"IsVipImitationEnabled\":true}")!;
        Check(!cfg.VipImitation && !cfg.IsVipImitationEnabled, "legacy membership configuration reactivated");
        cfg.VipImitation = true; cfg.IsVipImitationEnabled = true;
        Check(!cfg.VipImitation && !cfg.IsVipImitationEnabled, "membership setter reactivated");
        string json = JsonSerializer.Serialize(cfg);
        Check(!json.Contains("\"VipImitation\"") && !json.Contains("\"IsVipImitationEnabled\""), "removed membership settings serialized");
        using var tap = new SocketTap();
        tap.VipImitation = true; tap.VipHealFix = true;
        Check(!tap.VipImitation && !tap.VipHealFix, "tap membership rewrites enabled");
        Check(tap.RealIsVip == -1, "membership state fabricated");
        Check(!tap.InjectAllRecover(), "membership recovery injection");
        Check(typeof(SocketTap).GetMethod("QueueFakeRecoverReply") is null, "fake recovery frame builder remains");
        var wire = typeof(CombatModeWire);
        foreach(string name in new[]{"TryImitateVip","TryReadSelfVip","TryFixVipHeal"})
            Check(wire.GetMethod(name) is null, "membership implementation remains: "+name);
        Check(typeof(SocketTap).GetMethod("AppendPendingVipHeal", BindingFlags.NonPublic|BindingFlags.Static) is null, "fake success delivery remains");
        SpellForge.Enabled = true;
        Check(!SpellForge.Enabled, "membership spell enabled");
        byte[] original = [9, 5, 2, 7, 6, 1];
        Check(!SpellForge.TryBoostMagicUse(original, out var result) && original.SequenceEqual(result), "spell list modified");
        try { SpellForge.BuildFlyState(1); throw new InvalidOperationException("state frame constructed"); }
        catch(NotSupportedException) { count++; }
        try { SpellForge.BuildLandState(1); throw new InvalidOperationException("land frame constructed"); }
        catch(NotSupportedException) { count++; }
        return count;
    }
}
