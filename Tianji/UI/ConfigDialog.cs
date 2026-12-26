using System.Reflection;
using System.Runtime.InteropServices;
using Tianji.Core;

namespace Tianji.UI;

/// <summary>设置面板：自动枚举 AppConfig 上的 bool 开关，键名与原版配置一致。</summary>
public sealed class ConfigDialog : ClientSurfaceForm
{
    private readonly List<(PropertyInfo Prop, CheckBox Box)> _items = new();
    private readonly bool _dark;
    private Image? _headerLogo;

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _headerLogo?.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!_dark) return;
        try
        {
            int one = 1;
            DwmSetWindowAttribute(Handle, 20, ref one, sizeof(int));
        }
        catch { }
    }

    public ConfigDialog(bool dark = false)
    {
        _dark = dark;
        Text = dark ? "天机 · 设置" : "设置";
        ClientSize = new Size(420, 600);
        StartPosition = FormStartPosition.CenterParent;
        var panel = new ClientGlassPanel { Dock = DockStyle.Fill, AutoScroll = true };
        var ok = new Button { Text = "保存", Dock = DockStyle.Bottom, Height = 34 };
        Controls.Add(panel);
        Controls.Add(ok);
        if (dark)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            BackColor = TianjiBrand.Ink;
            ForeColor = TianjiBrand.Paper;
            panel.BackColor = TianjiBrand.Ink;
            ok.BackColor = TianjiBrand.Ink2;
            ok.Font = TianjiBrand.Sans(10.5f);
            ok.ForeColor = TianjiBrand.Paper;
            ok.FlatStyle = FlatStyle.Flat;
            ok.FlatAppearance.BorderColor = TianjiBrand.Line2;
            ok.FlatAppearance.MouseOverBackColor = TianjiBrand.Hover;
            ok.FlatAppearance.MouseDownBackColor = TianjiBrand.Line;
        }

        if (dark)
        {
            var header = new ClientGlassPanel { Dock = DockStyle.Top, Height = 34, BackColor = TianjiBrand.Ink };
            header.Paint += (_, e) =>
            {
                if (LiquidGlassTheme.Active) LiquidGlassTheme.Material(e.Graphics, header.ClientRectangle, LiquidGlassTheme.Panel, LiquidGlassTheme.Radius);
                else e.Graphics.Clear(TianjiBrand.Ink);
                if (_headerLogo is not null) e.Graphics.DrawImage(_headerLogo, new RectangleF(10, 10, 14, 14));
                TextRenderer.DrawText(e.Graphics, "天机 · 设置", TianjiBrand.Sans(11),
                    new Rectangle(32, 0, 260, 34), LiquidGlassTheme.Active ? LiquidGlassTheme.Text : TianjiBrand.Paper,
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
                using var line = new Pen(TianjiBrand.Line, 1f);
                e.Graphics.DrawLine(line, 0, 33, header.Width, 33);
            };
            header.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
            };
            var close = new Button
            {
                Text = "×", Dock = DockStyle.Right, Width = 42, FlatStyle = FlatStyle.Flat,
                BackColor = TianjiBrand.Ink, ForeColor = TianjiBrand.Paper,
                Font = TianjiBrand.Sans(13), TabStop = false, Cursor = Cursors.Hand
            };
            close.FlatAppearance.BorderSize = 0;
            close.FlatAppearance.MouseOverBackColor = TianjiBrand.Hover;
            close.FlatAppearance.MouseDownBackColor = TianjiBrand.Line;
            close.Click += (_, _) => Close();
            header.Controls.Add(close);
            Controls.Add(header);
            header.BringToFront();
            panel.Dock = DockStyle.None;
            panel.Bounds = new Rectangle(0, 34, ClientSize.Width, ClientSize.Height - 34 - 34);
            try
            {
                var logo = Path.Combine(AppContext.BaseDirectory, "assets", "tianji", "logo_icon.png");
                if (File.Exists(logo))
                {
                    using var src = Image.FromFile(logo);
                    _headerLogo = new Bitmap(src);
                }
            }
            catch { }
        }

        int y = 8;
        foreach (var p in typeof(AppConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.PropertyType != typeof(bool)) continue;
            CheckBox cb = dark
                ? new TianjiCheck
                {
                    Text = p.Name,
                    Left = 12,
                    Top = y,
                    Width = 380,
                    Checked = (bool)(p.GetValue(Program.Config) ?? false)
                }
                : new CheckBox
                {
                    Text = p.Name,
                    Left = 12,
                    Top = y,
                    Width = 380,
                    Checked = (bool)(p.GetValue(Program.Config) ?? false)
                };
            panel.Controls.Add(cb);
            _items.Add((p, cb));
            y += 26;
        }

        ok.Click += (_, _) =>
        {
            foreach (var (prop, box) in _items) prop.SetValue(Program.Config, box.Checked);
            Program.Config.Save();
            Close();
        };
    }
}
