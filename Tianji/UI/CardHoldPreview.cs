namespace Tianji.UI;

/// <summary>按住宠物卡片后暂时显示百分比，释放或取消时还原。</summary>
internal sealed class CardHoldPreview : IDisposable
{
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 400 };
    private readonly Action<int> _show;

    public int Index { get; private set; } = -1;
    public bool Visible { get; private set; }

    public CardHoldPreview(Action<int> show)
    {
        _show = show;
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            if (Index < 0) return;
            Visible = true;
            _show(Index);
        };
    }

    public void Begin(CardVm[]? cards, int index)
    {
        Cancel();
        if (cards is null || index < 0 || index >= cards.Length || cards[index] is not { Placeholder: false }) return;
        Index = index;
        _delay.Start();
    }

    public void Cancel()
    {
        if (Index < 0) return;
        _delay.Stop();
        Index = -1;
        if (!Visible) return;
        Visible = false;
        _show(-1);
    }

    public void Dispose()
    {
        Index = -1;
        Visible = false;
        _delay.Dispose();
    }
}
