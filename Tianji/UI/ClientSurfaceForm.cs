using Tianji.Core;

namespace Tianji.UI;

internal interface IClientGameSurface { }

/// <summary>所有自有窗口的视觉底层；不改变窗口样式、缩放、焦点、命中或业务事件。</summary>
public class ClientSurfaceForm : Form
{
    private ClientTransition? _windowTransition;
    private bool _closingByTransition, _finishWindowClose;
    private double _restingOpacity = 1;
    private bool _restingTransparency;

    // 普通子窗只作材质适配。非模态的业务窗口可单独选择加入。
    protected virtual bool UseWindowTransition => Modal && this is not (GameForm or LauncherForm);

    protected override void WndProc(ref Message m)
    {
        if (!WindowPrintContext.IsPrintMessage(m.Msg)) { base.WndProc(ref m); return; }
        using var print = WindowPrintContext.Enter(this, m);
        if (!print.IsUsable) { m.Result = IntPtr.Zero; return; }
        base.WndProc(ref m);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (LiquidGlassTheme.Active && TopLevel && FormBorderStyle != FormBorderStyle.None)
            AppearanceTheme.ApplyTitleBar(this, TjTheme.Dark);
    }
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (LiquidGlassTheme.Active)
        {
            TjTheme.DarkForm(this); // 完成派生构造后才记录原貌，撤包继续使用同一套缓存。
        }
        if (!TopLevel || !UseWindowTransition || !ClientTransition.Enabled || !Visible
            || _closingByTransition || DialogResult != DialogResult.None) return;
        _restingOpacity = Opacity;
        _restingTransparency = AllowTransparency;
        (_windowTransition ??= new()).Begin(this, t => Opacity = _restingOpacity * (.28 + .72 * t), RestoreWindowVisuals);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        bool interactiveClose = e.CloseReason == CloseReason.UserClosing || Modal && e.CloseReason == CloseReason.None;
        if (_closingByTransition && interactiveClose && !_finishWindowClose)
        {
            e.Cancel = true;
            return;
        }
        if (interactiveClose && !_finishWindowClose && !e.Cancel && TopLevel && Visible
            && UseWindowTransition && ClientTransition.Enabled)
        {
            // 模态循环取消第一次关闭时会清空 DialogResult，必须保留原来的选择。
            var result = DialogResult;
            double start = Opacity;
            if (_windowTransition is null)
            {
                _restingOpacity = start;
                _restingTransparency = AllowTransparency;
            }
            _closingByTransition = e.Cancel = true;
            (_windowTransition ??= new()).Begin(this, t => Opacity = start * (1 - .88 * t), () =>
            {
                _finishWindowClose = true;
                try
                {
                    if (Modal) DialogResult = result == DialogResult.None ? DialogResult.Cancel : result;
                    else Close();
                }
                finally
                {
                    if (!Modal && !IsDisposed)
                    {
                        _finishWindowClose = _closingByTransition = false;
                        RestoreWindowVisuals();
                    }
                }
            }, closing: true);
            return;
        }
        _windowTransition?.Stop();
        base.OnFormClosing(e);
        if (_finishWindowClose || _closingByTransition)
        {
            _finishWindowClose = _closingByTransition = false;
            // 派生窗仍可在 base 返回后取消关闭，例如画面设置正在更换组件。
            if (e.Cancel) RestoreWindowVisuals();
            else if (IsHandleCreated && !IsDisposed && !Disposing)
                BeginInvoke(new Action(() => { if (Visible && !_closingByTransition) RestoreWindowVisuals(); }));
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible || _windowTransition is null) return;
        _windowTransition.Stop();
        _finishWindowClose = _closingByTransition = false;
        if (!Disposing && !IsDisposed && TopLevel) RestoreWindowVisuals();
    }

    internal void CancelVisualClose()
    {
        if (!_closingByTransition || _finishWindowClose) return;
        _windowTransition?.Stop();
        _closingByTransition = false;
        RestoreWindowVisuals();
    }

    private void RestoreWindowVisuals()
    {
        if (Disposing || IsDisposed) return;
        if (Opacity != _restingOpacity) Opacity = _restingOpacity;
        // 结束后恢复常态窗口样式，避免整个对话框继续走 layered 捕获。
        if (AllowTransparency != _restingTransparency) AllowTransparency = _restingTransparency;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _windowTransition?.Dispose();
            _windowTransition = null;
        }
        base.Dispose(disposing);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (LiquidGlassTheme.Active && BackgroundImage is null
            && this is not GameForm and not LauncherForm and not FloatingWatcher and not BroadcastForm)
            LiquidGlassTheme.Canvas(e.Graphics, ClientRectangle);
    }
}

/// <summary>仅普通不透明容器铺材质；已有Paint事件仍在背景之后绘制。</summary>
internal static class ClientPanelSurface
{
    public static void Paint(Control c, Graphics g)
    {
        if (!LiquidGlassTheme.Active || c.BackgroundImage is not null || c.BackColor.A != 255
            || c.Width < 24 || c.Height < 18 || !LiquidGlassTheme.IsSurface(c.BackColor)) return;
        LiquidGlassTheme.Material(g, c.ClientRectangle, TjTheme.AF(c.BackColor), LiquidGlassTheme.Radius);
    }
}
internal class ClientGlassPanel : Panel
{
    protected override void OnPaintBackground(PaintEventArgs e)
    { base.OnPaintBackground(e); ClientPanelSurface.Paint(this, e.Graphics); }
}
internal class ClientGlassFlowPanel : FlowLayoutPanel
{
    protected override void OnPaintBackground(PaintEventArgs e)
    { base.OnPaintBackground(e); ClientPanelSurface.Paint(this, e.Graphics); }
}
internal class ClientGlassTablePanel : TableLayoutPanel
{
    protected override void OnPaintBackground(PaintEventArgs e)
    { base.OnPaintBackground(e); ClientPanelSurface.Paint(this, e.Graphics); }
}
