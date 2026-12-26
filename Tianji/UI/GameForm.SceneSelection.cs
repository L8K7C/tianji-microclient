using System.Drawing;
using Tianji.Core;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private string _sceneText = "102";

    /// <summary>场景号输入框（盖在自绘 combo 的 EditRect 上）：直接打字改数字，不再一按就弹下拉。</summary>
    private TextBox? _sceneEdit;
    private int SceneToolIndex => Array.FindIndex(TjLayout.Tools, t => t.Kind == "combo");

    private void EnsureSceneEditor()
    {
        if (_sceneEdit is not null || _chrome is null || SceneToolIndex < 0) return;
        _sceneEdit = new TextBox
        {
            AutoSize = false,
            BorderStyle = BorderStyle.None,
            Text = _sceneText,
            MaxLength = 64,
            PlaceholderText = "编号或名称",
            ImeMode = ImeMode.On,
            Font = SceneEditorFont(),
            BackColor = Color.White,
            ForeColor = Color.Black,
            TextAlign = HorizontalAlignment.Left,
            Visible = !_collapsed,
        };
        _sceneEdit.TextChanged += (_, _) => _sceneText = _sceneEdit.Text;
        _sceneEdit.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; JumpToSceneText(); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; _sceneEdit.Text = _sceneText; }
        };
        PlaceSceneEditor();
    }

    private Font SceneEditorFont() => UiFont.Pt(UiFont.DefaultFamily, 9f * _ui);

    // 初次显示、切换模式和缩放共用物理像素坐标。小比例下不让编辑框盖住上下边线。
    private static Rectangle SceneEditorBounds(Rectangle box, float scale)
    {
        int height = Math.Min(box.Height, Math.Max(14, (int)Math.Round(12f * scale) + 4));
        return new Rectangle(box.X, box.Y + (box.Height - height) / 2, box.Width, height);
    }

    /// <summary>场景号输入框：经典放在顶栏 combo 里，紧凑放在底栏「换服」右边。</summary>
    private void PlaceSceneEditor()
    {
        if (_sceneEdit is null) return;
        // 紧凑界面的场景号框在底栏：平行视界下底栏在拓展窗，框也要搬过去（坐标系一样）
        var host = _compactUi ? BottomHost : _chrome;
        if (!ReferenceEquals(_sceneEdit.Parent, host)) { _sceneEdit.Parent?.Controls.Remove(_sceneEdit); host.Controls.Add(_sceneEdit); }
        Rectangle box;
        if (_compactUi)
        {
            box = S(Rectangle.Inflate(CompactSceneBox, -3, -3));
        }
        else
        {
            int idx = SceneToolIndex;
            if (idx < 0) return;
            box = S(TjLayout.Tools[idx].EditRect.R);
        }
        _sceneEdit.Bounds = SceneEditorBounds(box, _ui);
        _sceneEdit.Visible = _compactUi || !_collapsed;
        _sceneEdit.BringToFront();
    }

    /// <summary>编号优先，名称仅在唯一匹配时直接跳转。</summary>
    private void JumpToSceneText()
    {
        if (!TryParseSceneDestination(_sceneText, out ushort target, out ushort? version))
        {
            string query = _sceneText.Trim();
            if (query.All(c => char.IsAsciiDigit(c) || c == '.'))
            {
                SetStatus("请输入地图名称、编号或编号.版本，如 102.2。");
                return;
            }
            var matches = SceneCatalog.Search(SceneCatalog.All(), query);
            if (matches.Count == 0) { SetStatus($"未找到地图「{query}」。"); return; }
            if (!SceneCatalog.UniqueName(matches, query))
            {
                SetStatus("匹配到多个地图，请选择后再跳转。");
                ShowSceneList(SceneToolIndex);
                return;
            }
            var hit = matches[0];
            if (!TryParseSceneDestination(hit.Ver > 1 ? $"{hit.Id}.{hit.Ver}" : hit.Id.ToString(), out target, out version))
            { SetStatus("地图编号或版本无效。"); return; }
        }
        const ushort greenArena = 102;
        const ushort newArenaVersion = 2;
        if (target == greenArena) version ??= newArenaVersion;
        if (version.HasValue && _battle is { InBattle: true })
        {
            SetStatus("请结束战斗后再跳转场景。");
            return;
        }
        string destination = version is ushort v ? $"{target}.{v}" : target.ToString();
        if (_battle is { SceneReady: true } requested)
        {
            if (requested.InBattle || requested.MatchRequestAt != 0 || _routineBusy || RoutineSettling
                || Replaying)
            { SetStatus("跳转：请等当前对战、匹配或操作结束。"); return; }
            CancelTheaterForManualNavigation(target);
        }
        if (_battle is { SceneReady: true } && _battle.JumpRaw(target, version))
            SetStatus($"跳转：已发往场景 {destination}（{SceneCatalog.NameOf(target, version ?? 0)}）");
        else
            SetStatus($"跳转：场景 {destination} 未生效（还没进场景或已在目标场景）");
    }

    private static bool TryParseSceneDestination(string text, out ushort scene, out ushort? version)
    {
        var input = text.AsSpan().Trim();
        int dot = input.IndexOf('.');
        var scenePart = dot < 0 ? input : input[..dot];
        const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.None;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        version = null;
        if (!ushort.TryParse(scenePart, style, culture, out scene) || scene == 0) return false;
        if (dot < 0) return true;
        if (!ushort.TryParse(input[(dot + 1)..], style, culture, out ushort parsed) || parsed == 0) return false;
        version = parsed;
        return true;
    }

    /// <summary>
    /// 场景下拉：点 combo 右侧箭头弹出；位置按当前 DPI 的物理坐标算，避免 150%/175% 偏移。
    /// 输入区仍然由 _sceneEdit 直接打字，列表只用来参考编号/名字。
    /// </summary>
    private void ShowSceneList(int toolIndex)
    {
        if ((uint)toolIndex >= (uint)TjLayout.Tools.Length) return;
        var tool = TjLayout.Tools[toolIndex];
        int cur = TryParseSceneDestination(_sceneText, out ushort c, out _) ? c : 0;
        var f = new SceneListForm(cur, dropdown: true, query: cur == 0 ? _sceneText.Trim() : "");
        UiScaling.ApplyForm(f, _ui);
        var scaledAnchor = S(new Rectangle(tool.Rect.R.X, tool.Rect.R.Bottom, 0, 0));
        var anchor = _sceneEdit is { Visible: true } edit
            ? edit.PointToScreen(new Point(0, edit.Height))
            : _chrome.PointToScreen(new Point(scaledAnchor.X, scaledAnchor.Y));
        var screen = Screen.FromControl(this).WorkingArea;
        int x = anchor.X;
        if (x + f.Width > screen.Right) x = Math.Max(screen.Left, screen.Right - f.Width);
        int y = anchor.Y + 2;
        if (y + f.Height > screen.Bottom) y = Math.Max(screen.Top, anchor.Y - f.Height - 2);
        f.Location = new Point(x, y);
        f.Picked += (id, ver) =>
        {
            _sceneText = ver > 1 ? $"{id}.{ver}" : id.ToString();
            if (_sceneEdit is not null) _sceneEdit.Text = _sceneText;
            InvalidateChrome(new Rectangle(0, 0, TjLayout.WinW, TjLayout.Toolbar.Height));
            SetStatus($"场景编号：{_sceneText}（{Tianji.Core.SceneCatalog.NameOf(id)}）");
        };
        f.Deactivate += (_, _) => { try { f.Close(); } catch { } };
        f.Show(this);
        f.BringToFront();
    }
}
