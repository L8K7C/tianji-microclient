using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

public sealed partial class GameForm
{
    private const int NingHeadH = 30, NingCounterHeaderWidth = 232, NingGap = 1, NingHelperBodyH = 133;
    private bool _ningReady, _ningOpen, _ningPinned, _ningClosingHelper, _ningEnabledBefore;
    private bool _ningPositioning, _ningHostLayout;
    private bool _ningLineupWanted = true, _ningReportWanted = true;
    private string? _ningNarrowPane;
    private int _ningCounterScroll;
    private WorkspaceCardLayout _ningLayout;
    private Rectangle _ningWorkArea;
    private Panel? _ningDock;
    private Panel? _ningPageClip;
    private NingguangCard? _ningCounterCard, _ningReportCard, _ningLineupCard, _ningHelper;
    private ChromeSurface? _ningCounterSurface, _ningPageSurface;
    private BroadcastForm? _ningReport;
    private FloatingWatcher? _ningLineup;
    private BattleBroadcast? _ningReportSource;
    private Control? _ningHostedPage;
    private readonly Dictionary<string, Button> _ningDockButtons = new();
    private readonly Dictionary<Control, int> _ningThemedPages = new();
    private readonly ClientTransition _ningPageMotion = new();
    private ContextMenuStrip? _ningMenu;

    private bool NingguangEnabled => _ningReady && !_compactUi && !_parallel && LiquidGlassTheme.CardWorkspace;
    private int NingDockY => TjLayout.GameArea.Bottom;
    private int NingDockBottom => NingPx(NingDockY) + NingPx(NingHeadH);
    private int NingCounterHeight
    {
        get
        {
            int full = NingPx(NingHeadH) + NingPx(NingHelperBodyH + BadgeExtraHeight);
            int baseCards = NingPx(NingHeadH) + NingPx(NingHelperBodyH);
            int room = _ningWorkArea.Height - NingPx(TitleBarH - FoldDesign) - NingPx(NingDockY) - S(TjLayout.StatusBar).Height;
            return _ningWorkArea.IsEmpty ? full : Math.Clamp(room, baseCards, full);
        }
    }
    private int NingCounterBottom => NingPx(NingDockY) + NingCounterHeight;
    private int NingStatusY => Math.Max(LiveMode ? NingPx(TjLayout.StatusBar.Y + BadgeExtraHeight) : 0,
        NingCounterBottom + _ningLayout.BottomHeight);
    private int ChromePixelHeight => NingguangEnabled ? NingStatusY + S(TjLayout.StatusBar).Height
        : (int)Math.Round((TjLayout.WinH + BadgeExtraHeight) * _ui);
    private int NingPx(int value) => (int)Math.Round(value * _ui);
    private string NingCurrentPage => _activeTab >= 0 && _activeTab < _tabs.Length ? _tabs[_activeTab].Text : "";

    private void InitNingguangWorkspace()
    {
        if (_chromeOnly) return;
        _battleAssist.WorkspaceVisibilityChanged += SetNingguangSideVisibility;
        Shown += (_, _) =>
        {
            if (SnapshotMode) return;
            _ningReady = true;
            SyncNingguangSkin();
        };
        Move += (_, _) =>
        {
            if (!NingguangEnabled || _ningPositioning || _ningHostLayout || _animating || !Visible
                || Left <= -10000 || WindowState == FormWindowState.Minimized) return;
            if (Screen.FromControl(this).WorkingArea != _ningWorkArea) ApplyToolbarFold();
        };
    }

    private void UpdateNingguangScale()
    {
        if (_ningDock is null) return;
        int i = 0;
        foreach (var button in _ningDock.Controls.OfType<Button>().OrderBy(b => b.Left))
            button.Bounds = S(new Rectangle(2 + i++ * 72, 3, 69, NingHeadH - 6));
        _ningCounterCard?.SetHeaderScale(NingPx(NingHeadH), _ui, NingPx(NingCounterHeaderWidth));
        foreach (var card in new[] { _ningHelper, _ningReportCard, _ningLineupCard })
            card?.SetHeaderScale(NingPx(NingHeadH), _ui, 0);
        if (_ningCounterSurface is not null) _ningCounterSurface.Scale = _ui;
        if (_ningPageSurface is not null) _ningPageSurface.Scale = _ui;
        if (_ningHostedPage is not null) ReturnNingguangPage();
        _ningReport?.SetUiScale(_ui);
    }

    private void SyncNingguangSkin()
    {
        if (NingguangEnabled && !_ningEnabledBefore)
        {
            _ningEnabledBefore = true;
            _ningOpen = NingguangPageControl() is not null;
            _floating?.Hide();
            _broadcastForm?.Hide();
            // Suspend 保留了原控件，重新进入时先用最新卡片计算高度。
            if (!LiveMode && _ningLineup is { IsDisposed: false } lineup) BindLineup(lineup);
        }
        else if (!NingguangEnabled && _ningEnabledBefore)
        {
            SuspendNingguangWorkspace();
            if (_activeTab >= 0 && _activeTab < _tabs.Length) SwitchTab(_activeTab);
            BindFloating();
            if (Program.Config.IsBroadcastExpanded) OpenBroadcast();
        }
        else if (!NingguangEnabled) return;
        ApplyToolbarFold();
    }

    private void SuspendNingguangWorkspace()
    {
        _ningEnabledBefore = _ningOpen = _ningClosingHelper = false;
        _ningNarrowPane = null;
        ReturnNingguangPage();
        _ningMenu?.Close();
        if (_ningDock is { } dock) { dock.Hide(); dock.Parent = null; }
        foreach (var panel in new[] { _ningCounterCard, _ningReportCard, _ningLineupCard, _ningHelper })
            panel?.Suspend();
        _battleAssist.SyncWorkspaceVisibility(false, Program.Config.IsDetectionFloating, _broadcastForm?.Visible == true);
        _battleAssist.SetBattleOut(LiveMode || _broadcastForm?.Visible == true);
    }

    private void DisposeNingguangWorkspace()
    {
        SuspendNingguangWorkspace();
        _ningPageMotion.Dispose();
        _ningMenu?.Dispose();
        _ningDock?.Dispose();
    }

    private void FitNingguangHost()
    {
        if (!Visible || _ningPositioning || WindowState != FormWindowState.Normal) return;
        var target = WorkspaceCardLayout.ClampCard(Location, Size, _ningWorkArea);
        if (target == Location) return;
        _ningPositioning = true;
        try { Location = target; }
        finally { _ningPositioning = false; }
    }

    private WorkspaceCardLayout PlanNingguangWorkspace(int gameWidth)
    {
        if (!NingguangEnabled) return default;
        _ningWorkArea = Screen.FromControl(this).WorkingArea;
        int below = _ningWorkArea.Height - NingPx(TitleBarH - FoldDesign) - NingCounterBottom
            - S(TjLayout.StatusBar).Height - NingPx(4);
        if (below < NingPx(NingHeadH + 22)) below = 0;
        return WorkspaceCardLayout.Plan(_ningOpen, _ningPinned, LiveMode, _ningWorkArea.Width, gameWidth,
            NingPx(NingGap), NingPx(320), NingPx(352), NingPx(NingHeadH + NingHelperBodyH), below);
    }

    private void RefreshNingguangLayout()
    {
        if (!NingguangEnabled || _ningHostLayout) return;
        int gameWidth = NingPx(TjLayout.WinW);
        if (PlanNingguangWorkspace(gameWidth) != _ningLayout) ApplyToolbarFold();
        else LayoutNingguangWorkspace(gameWidth, NingPx(TitleBarH));
    }

    private void EnsureNingguangChrome()
    {
        if (_ningDock is not null) return;
        _ningDock = new ClientGlassPanel { Visible = false };
        (string Name, string Label)[] entries =
        [
            ("基础设置", "设置"), ("对战助手", "对战"), ("宠物助手", "宠物"), ("回放助手", "回放"),
            ("外观助手", "外观"), ("更多功能", "更多"),
            ("战斗播报", "战斗播报"), ("本阵点兵", "本阵点兵"), ("全部归位", "全部归位"),
        ];
        for (int i = 0; i < entries.Length; i++)
        {
            var (name, label) = entries[i];
            var button = new TjButton { Text = label, AccessibleName = name, TabStop = true };
            button.Bounds = S(new Rectangle(2 + i * 72, 3, 69, NingHeadH - 6));
            button.Click += (_, _) => OpenNingguangTool(name);
            UiMotion.Hook(button);
            _ningDock.Controls.Add(button);
            _ningDockButtons.Add(name, button);
        }
        Controls.Add(_ningDock);

        _ningCounterCard = NewNingguangCard("计数助手", alternate: "我方", alternateAction: () =>
        {
            ToggleWatcherSide();
        }, headerReserve: NingPx(NingCounterHeaderWidth));
        _ningCounterCard.ReturnedHome += () => _ningDock.BringToFront();
        _ningCounterSurface = new ChromeSurface
        {
            Scale = _ui,
            PaintHook = g => _watcher.Paint(g, new Rectangle(TjLayout.Content.Location,
                new Size(TjLayout.Content.Width, TjLayout.Content.Height + BadgeExtraHeight))),
            HoverHook = ChromeHover, DownHook = ChromeDown, UpHook = ChromeUp, LeaveHook = ChromeLeave,
        };
        _ningCounterSurface.MouseCaptureChanged += ChromeCaptureChanged;
        _ningCounterSurface.MouseWheel += (_, e) =>
        {
            int next = Math.Clamp(_ningCounterScroll - e.Delta / 4, 0, NingCounterScrollLimit);
            if (next == _ningCounterScroll) return;
            _ningCounterScroll = next;
            _watcherHold.Cancel();
            _badgeTip.Hide(_ningCounterSurface);
            PlaceNingguangCounterSurface();
        };
        _ningCounterCard.Body.Controls.Add(_ningCounterSurface);
        _ningCounterCard.Body.ClientSizeChanged += (_, _) => PlaceNingguangCounterSurface();

        _ningReportCard = NewNingguangCard("战斗播报", close: () => ToggleNingguangSide("战斗播报"));
        _ningLineupCard = NewNingguangCard("本阵点兵", close: () => ToggleNingguangSide("本阵点兵"));
        _ningLineupCard.Body.AutoScroll = true;
        _ningLineup = new FloatingWatcher(embedded: true);
        _ningLineupCard.Body.Controls.Add(_ningLineup);
        _ningLineup.Show();
        BindLineup(_ningLineup);

        _ningHelper = NewNingguangCard("", placement: () =>
        {
            _ningPinned = !_ningPinned;
            RefreshNingguangLayout();
        }, close: CloseNingguangCard);
        _ningHelper.Body.AutoScroll = true;
        _ningPageClip = new ClientGlassPanel();
        _ningPageSurface = new ChromeSurface { Scale = _ui };
        _ningPageClip.Controls.Add(_ningPageSurface);
        _ningHelper.Body.Controls.Add(_ningPageClip);
    }

    private NingguangCard NewNingguangCard(string title, Action? placement = null, Action? close = null,
        string? alternate = null, Action? alternateAction = null, int headerReserve = 0)
    {
        var card = new NingguangCard(title, NingPx(NingHeadH), _ui, placement, close, alternate, alternateAction, headerReserve);
        Controls.Add(card);
        return card;
    }

    private void OpenNingguangTool(string page)
    {
        if (!NingguangEnabled) return;
        if (page == "全部归位")
        {
            _ningCounterCard?.ReturnHome();
            _ningReportCard?.ReturnHome();
            _ningLineupCard?.ReturnHome();
            return;
        }
        if (page is "战斗播报" or "本阵点兵")
        {
            ToggleNingguangSide(page);
            return;
        }
        if (page == "更多功能")
        {
            _ningMenu ??= new ThemedContextMenuStrip();
            _ningMenu.Items.Clear();
            foreach (var tab in _tabs.Where(t => t.Text != "计数助手" && !_ningDockButtons.ContainsKey(t.Text)))
            {
                string name = tab.Text;
                _ningMenu.Items.Add(AppearanceTheme.Display(name), null, (_, _) => OpenNingguangTool(name));
            }
            var trigger = _ningDockButtons[page];
            _ningMenu.Show(trigger, new Point(0, trigger.Height));
            return;
        }
        int index = Array.FindIndex(_tabs, item => item.Text == page);
        if (index < 0) return;
        if (index == _activeTab && _ningOpen && !_ningClosingHelper
            && page is not ("折叠顶栏" or "联系对方" or "加入社群")) CloseNingguangCard();
        else SwitchTab(index);
    }

    private void SelectNingguangTab(int tab)
    {
        _ningClosingHelper = false;
        _ningOpen = tab != WatcherTab;
    }

    private void CloseNingguangCard()
    {
        if (!_ningOpen || _ningClosingHelper) return;
        _ningClosingHelper = true;
        if (_ningHelper is null) CompleteNingguangClose();
        else _ningHelper.SetShown(false, animate: true, completed: CompleteNingguangClose);
    }

    private void CompleteNingguangClose()
    {
        if (!_ningClosingHelper) return;
        _ningClosingHelper = _ningOpen = false;
        _ningHostedPage?.Hide();
        ReturnNingguangPage();
        // 固定卡收起后再回收窗口高度，避免动画期间裁掉内容。
        if (_ningHostLayout && IsHandleCreated) BeginInvoke(new Action(RefreshNingguangLayout));
        else RefreshNingguangLayout();
    }

    private void ReturnNingguangPage()
    {
        _ningPageMotion.Stop();
        if (_ningHostedPage is { IsDisposed: false } page) page.Parent = BottomHost;
        _ningHostedPage = null;
    }

    private Control? NingguangPageControl() => NingCurrentPage switch
    {
        "基础设置" => _basicSettings, "对战助手" => _battleAssist, "宠物助手" => _petAssistant,
        "改模助手" => _remodelPanel, "娱乐助手" => _funPanel, "查询助手" => _queryPanel,
        "回放助手" => _replayPanel, "外观助手" => _appearance, _ => null,
    };

    private Rectangle NingguangWorkBounds(int titleHeight) =>
        new(0, titleHeight, ClientSize.Width, Math.Max(0, ClientSize.Height - titleHeight - S(TjLayout.StatusBar).Height));

    private void LayoutNingguangWorkspace(int gameWidth, int titleHeight)
    {
        if (!NingguangEnabled || IsDisposed || Disposing) return;
        EnsureNingguangChrome();
        var dock = _ningDock!;
        if (!ReferenceEquals(dock.Parent, this)) dock.Parent = this;
        dock.BackColor = LiquidGlassTheme.Panel;
        int canvasY = titleHeight + _chrome.Top;
        int dockLeft = NingPx(NingCounterHeaderWidth);
        dock.Bounds = new Rectangle(dockLeft, canvasY + NingPx(NingDockY), gameWidth - dockLeft, NingPx(NingHeadH));
        dock.Show();

        var bounds = NingguangWorkBounds(titleHeight);
        var counter = _ningCounterCard!;
        counter.ApplySkin();
        // 六槽共用原来整条计数画布。右栏宽度只用于预留战报和本阵的位置。
        counter.Arrange(new Rectangle(0, canvasY + NingPx(NingDockY), gameWidth, NingCounterHeight), bounds);
        counter.SetShown(true);
        dock.BringToFront();
        int oldTop = NingPx(TjLayout.TabBar.Bottom);
        _ningCounterSurface!.BackColor = LiquidGlassTheme.Panel;
        PlaceNingguangCounterSurface();
        LayoutNingguangSide(gameWidth, titleHeight);

        _ningDockButtons["回放助手"].Visible = _tabs.Any(t => t.Text == "回放助手");
        UpdateNingguangDock();
        if (_ningClosingHelper) return;
        var helper = _ningHelper!;
        var page = _ningOpen ? NingguangPageControl() : null;
        if (page is null)
        {
            helper.SetShown(false);
            ReturnNingguangPage();
            return;
        }
        int revision = LiquidGlassTheme.Revision;
        if (!_ningThemedPages.TryGetValue(page, out int previous) || previous != revision)
        {
            TjTheme.DarkControlTree(page);
            _ningThemedPages[page] = revision;
        }
        helper.ApplySkin();
        helper.Title = AppearanceTheme.Display(NingCurrentPage);
        helper.SetPlacementText(_ningPinned ? "取消固定" : "固定");
        int fullHeight = NingPx(NingHeadH + NingHelperBodyH);
        bool pinned = _ningLayout.Placement == WorkspaceCardPlacement.Bottom;
        int y = pinned ? canvasY + NingCounterBottom : Math.Max(titleHeight, canvasY + NingPx(NingDockY) - fullHeight);
        helper.Arrange(new Rectangle(0, y, gameWidth, pinned ? _ningLayout.BottomHeight : fullHeight), bounds);
        _ningPageClip!.BackColor = LiquidGlassTheme.Panel;
        _ningPageClip.Size = new Size(gameWidth, NingPx(NingHelperBodyH));
        if (!ReferenceEquals(page, _ningHostedPage))
        {
            ReturnNingguangPage();
            var host = _ningPageSurface!;
            host.Bounds = new Rectangle(0, -oldTop, gameWidth, oldTop + NingPx(NingHelperBodyH));
            page.Parent = host;
            _ningHostedPage = page;
            page.Show();
            page.BringToFront();
            helper.Body.AutoScrollPosition = Point.Empty;
            helper.Body.AutoScrollMinSize = new Size(0, NingPx(NingHelperBodyH));
            helper.SetShown(true, animate: true);
            _ningPageMotion.Begin(host, t => host.Top = -oldTop + (int)Math.Round(NingPx(8) * (1 - t)));
        }
        else
        {
            helper.SetShown(true);
            if (!_ningPageMotion.Running) _ningPageSurface!.Top = -oldTop;
        }
        helper.BringToFront();
    }

    private void UpdateNingguangDock()
    {
        foreach (var (name, button) in _ningDockButtons)
        {
            bool active = name switch
            {
                "战斗播报" => _ningReportCard?.RequestedVisible == true,
                "本阵点兵" => _ningLineupCard?.RequestedVisible == true,
                "更多功能" => _ningOpen && !_ningDockButtons.ContainsKey(NingCurrentPage),
                _ => _ningOpen && name == NingCurrentPage,
            };
            button.BackColor = active ? LiquidGlassTheme.Selected : LiquidGlassTheme.Card;
            button.ForeColor = LiquidGlassTheme.Text;
            button.FlatAppearance.MouseOverBackColor = LiquidGlassTheme.Selected;
        }
    }

    private void SetNingguangSideVisibility(bool lineup, bool report)
    {
        if (!NingguangEnabled || LiveMode) return;
        if (_ningLayout.RailWidth == 0)
        {
            if (report != (_ningReportCard?.RequestedVisible == true)) ToggleNingguangSide("战斗播报");
            else if (lineup != (_ningLineupCard?.RequestedVisible == true)) ToggleNingguangSide("本阵点兵");
            return;
        }
        _ningLineupWanted = lineup;
        _ningReportWanted = report;
        LayoutNingguangSide(NingPx(TjLayout.WinW), NingPx(TitleBarH), animate: true);
    }

    private void ToggleNingguangSide(string name)
    {
        if (!NingguangEnabled || LiveMode) return;
        if (_ningLayout.RailWidth == 0)
        {
            bool isReport = name == "战斗播报";
            var card = isReport ? _ningReportCard : _ningLineupCard;
            bool shown = (isReport ? _ningReportWanted : _ningLineupWanted)
                && (_ningNarrowPane == name || card?.Floating == true);
            if (shown)
            {
                if (_ningNarrowPane == name) _ningNarrowPane = null;
                card?.ReturnHome();
            }
            else _ningNarrowPane = name;
            if (isReport) _ningReportWanted = !shown;
            else _ningLineupWanted = !shown;
        }
        else if (name == "战斗播报") _ningReportWanted = !_ningReportWanted;
        else _ningLineupWanted = !_ningLineupWanted;
        LayoutNingguangSide(NingPx(TjLayout.WinW), NingPx(TitleBarH), animate: true);
    }

    private void LayoutNingguangSide(int gameWidth, int titleHeight, bool animate = false)
    {
        if (_ningReportCard is not { } reportCard || _ningLineupCard is not { } lineupCard || _ningLineup is not { } lineup) return;
        if (LiveMode)
        {
            reportCard.SetShown(false);
            lineupCard.SetShown(false);
            UpdateNingguangDock();
            return;
        }
        var work = NingguangWorkBounds(titleHeight);
        bool rail = _ningLayout.RailWidth > 0;
        bool report = _ningReportWanted && (rail || _ningNarrowPane == "战斗播报" || reportCard.Floating);
        bool lineupShown = _ningLineupWanted && (rail || _ningNarrowPane == "本阵点兵" || lineupCard.Floating);
        int gap = NingPx(4), heading = NingPx(NingHeadH);
        int width = rail ? _ningLayout.RailWidth : Math.Min(gameWidth, NingPx(352));
        int x = rail ? gameWidth + NingPx(NingGap) : Math.Max(0, gameWidth - width - gap);
        int petHeight = lineup.MeasureEmbedded(width).Height;
        int available = Math.Max(0, work.Height - (rail && report && lineupShown ? gap : 0));
        int reportHeight = rail && report && lineupShown
            ? WorkspaceCardLayout.ReportHeight(available, petHeight + heading, NingPx(200), NingPx(180))
            : Math.Min(available, NingPx(rail ? 420 : 320));
        int lineupHeight = Math.Min(petHeight + heading, Math.Max(heading,
            rail && report && lineupShown ? available - reportHeight : available));
        int lineupY = rail && report && lineupShown ? work.Top + reportHeight + gap : Math.Max(work.Top, work.Bottom - lineupHeight);

        reportCard.ApplySkin();
        lineupCard.ApplySkin();
        reportCard.Arrange(new Rectangle(x, work.Top, width, reportHeight), work);
        lineupCard.Arrange(new Rectangle(x, lineupY, width, lineupHeight), work);
        if (report)
        {
            var form = EnsureNingguangReport();
            form.Bounds = reportCard.Body.ClientRectangle;
        }
        int safeWidth = Math.Max(1, width - (lineupHeight < petHeight + heading ? SystemInformation.VerticalScrollBarWidth : 0));
        lineup.SetUiScale(Math.Min(_ui, safeWidth / 320f));
        lineup.SetEmbeddedWidth(safeWidth);
        lineupCard.Body.AutoScrollMinSize = lineup.Size;
        reportCard.SetShown(report, animate);
        lineupCard.SetShown(lineupShown, animate);
        _battleAssist.SyncWorkspaceVisibility(true, lineupShown, report);
        _battleAssist.SetBattleOut(report);
        UpdateNingguangDock();
    }

    private void InvalidateNingguangCounter()
    {
        if (_ningCounterSurface is not { Visible: true } counter) return;
        if (_ningCounterCard?.HeaderAction is { } side)
        {
            string label = (_battleDisplay?.ShowMine ?? _showMine) ? "我方" : "对方";
            if (side.Text != label) side.Text = label;
        }
        counter.Invalidate();
    }

    private int NingCounterScrollLimit => Math.Max(0, NingPx(NingHelperBodyH + BadgeExtraHeight)
        - (_ningCounterCard?.Body.ClientSize.Height ?? 0));

    private void PlaceNingguangCounterSurface()
    {
        if (_ningCounterSurface is not { IsDisposed: false, Disposing: false } surface
            || _ningCounterCard?.Body is not { IsDisposed: false, Disposing: false } body) return;
        int oldTop = NingPx(TjLayout.TabBar.Bottom);
        int full = NingPx(NingHelperBodyH + BadgeExtraHeight);
        _ningCounterScroll = Math.Min(_ningCounterScroll, NingCounterScrollLimit);
        surface.Bounds = new Rectangle(0, -oldTop - _ningCounterScroll, body.ClientSize.Width, oldTop + full);
        InvalidateNingguangCounter();
    }

    private void PaintNingguangCounterNow()
    {
        if (!NingguangEnabled) return;
        if (_ningCounterSurface is { IsDisposed: false, Visible: true } counter) counter.Update();
    }

    private void BindNingguangLineup()
    {
        if (_ningLineup is not { IsDisposed: false } lineup) return;
        int old = lineup.ContentHeight;
        BindLineup(lineup);
        if (old != lineup.ContentHeight) LayoutNingguangSide(NingPx(TjLayout.WinW), NingPx(TitleBarH));
        if (_ningReportCard is { Visible: true } card)
            EnsureNingguangReport().Bounds = card.Body.ClientRectangle;
    }

    private BroadcastForm EnsureNingguangReport()
    {
        var source = _battle?.Broadcast;
        if (_ningReport is null || _ningReport.IsDisposed || !ReferenceEquals(_ningReportSource, source))
        {
            _ningReport?.Dispose();
            _ningReportSource = source;
            _ningReport = CreateBattleBroadcast(embedded: true);
            _ningReport.SetUiScale(_ui);
            _ningReportCard!.Body.Controls.Add(_ningReport);
            _ningReport.RefreshAppearance();
            _ningReport.Show();
        }
        return _ningReport;
    }
}
