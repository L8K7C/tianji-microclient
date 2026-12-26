namespace Tianji.Core.Combat;

/// <summary>普通压血临时卸血脉。保存实际装备选项，失败和取消后也核实恢复；不推测血脉ID。</summary>
internal sealed class PressureBloodlinePause
{
    public const uint Unequipped = 4;
    public uint? OriginalIndex { get; private set; }
    public bool NeedsRestore { get; private set; }

    // change的参数为“预期当前选项、新选项、取消令牌”。发送前的真实状态也必须匹配。
    public async Task<bool> PauseAsync(Func<CancellationToken, Task<uint?>> read,
        Func<uint, uint, CancellationToken, Task<bool>> change, CancellationToken ct)
    {
        if (NeedsRestore) throw new InvalidOperationException("上次临时卸血脉还未恢复");
        var current = await read(ct);
        if (current is not { } original || !BloodGiftWire.ValidIndex(original)) return false;
        OriginalIndex = original;
        if (original == Unequipped) return true;
        // 请求可能已被服务端执行，即使回执超时／取消，也要在finally查询并恢复。
        NeedsRestore = true;
        if (!await change(original, Unequipped, ct)) return false;
        return await read(ct) == Unequipped;
    }

    public async Task<bool> RestoreAsync(Func<CancellationToken, Task<uint?>> read,
        Func<uint, uint, CancellationToken, Task<bool>> change)
    {
        if (!NeedsRestore) return true;
        if (OriginalIndex is not { } original) return false;
        var current = await read(CancellationToken.None);
        if (current != original)
        {
            // 他人已改成另一个血脉或状态未知时，不覆盖，不猜成“已卸下”。
            if (current != Unequipped) return false;
            await change(Unequipped, original, CancellationToken.None);
            if (await read(CancellationToken.None) != original) return false;
        }
        NeedsRestore = false;
        return true;
    }
}
