using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Tianji.UI;

/// <summary>一个 UI 计时器，只在短暂交互中工作；空闲/隐藏/最小化/禁用立即退出。</summary>
internal static class UiMotion
{
    private sealed class State
    {
        public float Value, From, To;
        public long Started;
        public int Duration;
    }
    private static readonly ConditionalWeakTable<Control, State> States = new();
    private static readonly List<Control> Running = new();
    private static System.Windows.Forms.Timer? _timer;
    public static void Hook(Control c)
    {
        if (c is not (Button or CheckBox or RadioButton or ComboBox or TabControl or TjSpin or TjCombo)
            || States.TryGetValue(c, out _)) return;
        States.Add(c, new State());
        c.MouseEnter += (_, _) => Change(c, 1);
        c.MouseLeave += (_, _) => Change(c, 0);
        c.MouseDown += (_, _) => Change(c, .35f);
        c.MouseUp += (_, _) => Change(c, c.ClientRectangle.Contains(c.PointToClient(Control.MousePosition)) ? 1 : 0);
        c.GotFocus += (_, _) => Change(c, 1);
        c.LostFocus += (_, _) => Change(c, 0);
        c.VisibleChanged += (_, _) => { if (!c.Visible) Stop(c); };
        c.EnabledChanged += (_, _) => { if (!c.Enabled) Stop(c); };
        c.Disposed += (_, _) => Stop(c);
        if (c is not TjButton) c.Paint += (_, e) => PaintFeedback(c, e.Graphics);
    }
    public static void PaintFeedback(Control c, Graphics graphics)
    {
            if (!LiquidGlassTheme.Active || !States.TryGetValue(c, out var s) || s.Value <= 0 || c.Width < 5 || c.Height < 5) return;
            using var pen = new Pen(Color.FromArgb((int)(120 * s.Value), LiquidGlassTheme.Accent));
            using var path = TjTheme.Rounded(Rectangle.Inflate(c.ClientRectangle, -2, -2), TjTheme.BoxRadius);
            var old = graphics.SmoothingMode;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.DrawPath(pen, path);
            graphics.SmoothingMode = old;
    }
    private static bool CanAnimate(Control c) => LiquidGlassTheme.Active && LiquidGlassTheme.MotionMs > 0
        && c.Visible && c.Enabled && !c.IsDisposed && c.FindForm() is { WindowState: not FormWindowState.Minimized };
    private static void Change(Control c, float target)
    {
        if (!States.TryGetValue(c, out var s)) return;
        if (!CanAnimate(c)) { Stop(c); return; }
        s.From = s.Value; s.To = target; s.Started = Stopwatch.GetTimestamp(); s.Duration = LiquidGlassTheme.MotionMs;
        if (!Running.Contains(c))
        {
            if (Running.Count >= 32) Stop(Running[0]);
            Running.Add(c);
        }
        if (_timer is null) { _timer = new System.Windows.Forms.Timer { Interval = 16 }; _timer.Tick += Tick; }
        _timer.Start();
    }
    private static void Tick(object? sender, EventArgs e)
    {
        for (int i = Running.Count - 1; i >= 0; i--)
        {
            var c = Running[i];
            if (!CanAnimate(c)) { Stop(c); continue; }
            var s = States.GetValue(c, _ => new State());
            float t = Math.Clamp((float)(Stopwatch.GetElapsedTime(s.Started).TotalMilliseconds / Math.Max(1, s.Duration)), 0, 1);
            float eased = 1 - (1 - t) * (1 - t) * (1 - t);
            s.Value = s.From + (s.To - s.From) * eased;
            c.Invalidate();
            if (t >= 1) Running.RemoveAt(i);
        }
        if (Running.Count == 0) _timer?.Stop();
    }
    private static void Stop(Control c)
    {
        Running.Remove(c);
        if (States.TryGetValue(c, out var s)) s.Value = s.From = s.To = 0;
        if (!c.IsDisposed) c.Invalidate();
        if (Running.Count == 0) _timer?.Stop();
    }
    public static void StopAll()
    {
        foreach (var pair in States) Stop(pair.Key);
        _timer?.Stop();
    }
}
