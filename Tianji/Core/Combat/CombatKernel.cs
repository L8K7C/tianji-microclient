namespace Tianji.Core.Combat;

/// <summary>
/// 应用侧入口：定位 protocol/combat/data 并装配 <see cref="CombatRuntime"/>。
/// 一旦 ADF 代理（Core/Adf.cs + socket 钩子）落地，把 Session.Sender 接到真实连接、
/// </summary>
public static class CombatKernel
{
    /// <summary>从 exe 目录向上找 protocol/combat/data（支持 bin/Release/net8.0-windows 布局）。</summary>
    public static string? FindDataDirectory(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(startDirectory ?? AppContext.BaseDirectory);
        for (int depth = 0; dir is not null && depth < 8; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "protocol", "combat", "data");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static CombatRuntime? TryCreate(string? startDirectory = null)
    {
        if (!GameData.Ready)
        {
            var dataDir = startDirectory is null ? null : FindDataDirectory(startDirectory);
            GameData.Initialize(dataDir);
        }
        var catalog = GameData.Current;
        return catalog is null ? null : new CombatRuntime(catalog);
    }
}
