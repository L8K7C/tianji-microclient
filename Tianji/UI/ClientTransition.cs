namespace Tianji.UI;

/// <summary>短暂的界面过渡。中断时调用方可以直接结算到稳定布局。</summary>
internal sealed class ClientTransition : IDisposable
{
    private System.Windows.Forms.Timer? _timer;
    private Control? _surface;
    private Action<double>? _step;
    private Action? _completed;
    private long _started;
    private int _duration;

    internal static bool Enabled => LiquidGlassTheme.CardWorkspace && LiquidGlassTheme.MotionMs > 0
        && SystemInformation.IsMenuAnimationEnabled;

    internal bool Running => _step is not null;

    internal void Reveal(Control surface, IEnumerable<Control> controls)
    {
        Stop(complete: true);
        if (!Enabled || !surface.Visible) return;
        var items = controls.Where(c => c.Visible && c.Dock == DockStyle.None)
            .Select(c => (Control: c, Top: c.Top)).ToArray();
        if (items.Length == 0) return;
        int offset = Math.Max(2, (int)Math.Round(surface.DeviceDpi * 6 / 96d));
        Begin(surface, progress =>
        {
            int remaining = (int)Math.Round(offset * (1 - progress));
            surface.SuspendLayout();
            try
            {
                foreach (var (control, top) in items)
                    if (!control.IsDisposed && ReferenceEquals(control.Parent, surface)) control.Top = top + remaining;
            }
            finally { surface.ResumeLayout(performLayout: false); }
        });
    }

    internal static void HookTabs(TabControl tabs)
    {
        var animation = new ClientTransition();
        tabs.Disposed += (_, _) => animation.Dispose();
        tabs.SelectedIndexChanged += (_, _) =>
        {
            animation.Stop(complete: true);
            if (!Enabled || !tabs.Visible || tabs.SelectedTab is not { IsDisposed: false } page) return;
            var resting = page.Padding;
            int offset = Math.Max(2, (int)Math.Round(tabs.DeviceDpi * 6 / 96d));
            animation.Begin(page, progress =>
            {
                if (!page.IsDisposed)
                    page.Padding = new Padding(resting.Left, resting.Top + (int)Math.Round(offset * (1 - progress)),
                        resting.Right, resting.Bottom);
            });
        };
    }

    internal void Begin(Control surface, Action<double> step, Action? completed = null, bool closing = false)
    {
        Stop();
        if (surface.IsDisposed || surface.Disposing) return;
        if (!Enabled || !surface.Visible)
        {
            step(1);
            completed?.Invoke();
            return;
        }
        _surface = surface;
        _step = step;
        _completed = completed;
        _started = Environment.TickCount64;
        _duration = closing ? Math.Max(1, LiquidGlassTheme.MotionMs * 2 / 3) : LiquidGlassTheme.MotionMs;
        if (_timer is null)
        {
            _timer = new System.Windows.Forms.Timer { Interval = 16 };
            _timer.Tick += Tick;
        }
        step(0);
        _timer.Start();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_surface is not { IsDisposed: false, Disposing: false } surface) { Stop(); return; }
        if (!Enabled || !surface.Visible || surface.FindForm()?.WindowState == FormWindowState.Minimized)
        {
            Stop(complete: true);
            return;
        }
        double progress = Math.Clamp((Environment.TickCount64 - _started) / (double)_duration, 0, 1);
        if (progress >= 1) Stop(complete: true);
        else _step?.Invoke(1 - Math.Pow(1 - progress, 3));
    }

    internal void Stop(bool complete = false)
    {
        var step = _step;
        var completed = _completed;
        _timer?.Stop();
        _surface = null;
        _step = null;
        _completed = null;
        if (complete)
        {
            step?.Invoke(1);
            completed?.Invoke();
        }
    }

    public void Dispose()
    {
        Stop();
        _timer?.Dispose();
        _timer = null;
    }
}
