namespace Tianji.UI;

public sealed partial class GameForm
{
    private int _appliedWindowPercent;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (UiScaling.IsWindowScaleReset(keyData))
        {
            _appearance.ResetWindowScale();
            return true;
        }
#if TIANJI_FLASH_PROBE
        if (keyData == (Keys.Control | Keys.Shift | Keys.F9))
        {
            TakeVisualProbe();
            return true;
        }
#endif
        if (Environment.GetEnvironmentVariable("TIANJI_RENEW_TEST") == "1" &&
            keyData == (Keys.Control | Keys.Alt | Keys.R))
        {
            _ = ForceRenewForTestAsync();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void WindowScaleKeyDown(object? sender, KeyEventArgs e)
    {
        if (!UiScaling.IsWindowScaleReset(e.KeyData)) return;
        _appearance.ResetWindowScale();
        e.SuppressKeyPress = true;
    }

    private bool _applyingWindowScale;

    private void InitializeWindowScale()
    {
        ComputeUiScale();
        UiScaling.Current = _ui;
        _appliedWindowPercent = Program.Config.WindowScalePercent;
    }

    private void ApplyWindowScale()
    {
        int target = Program.Config.WindowScalePercent;
        if (_applyingWindowScale || _appliedWindowPercent == target) return;
        _applyingWindowScale = true;
        try
        {
            float previous = _ui;
            ComputeUiScale();
            if (_appliedWindowPercent == 0 || Math.Abs(previous - _ui) >= .001f)
            {
                ResetChromePointer();
                UiScaling.Current = _ui;
                LayoutScaledWindow();
            }
            // 只有整棵控件树同步成功才能把比例记为已应用。
            _appliedWindowPercent = target;
        }
        catch
        {
            _appliedWindowPercent = 0; // 下次即使 _ui 已经相等，也要重排未完成的控件。
            throw;
        }
        finally { _applyingWindowScale = false; }
        if (!IsDisposed && !Disposing && IsHandleCreated && Program.Config.WindowScalePercent != target)
            BeginInvoke(new Action(ApplyWindowScale));
    }

    private void LayoutScaledWindow()
    {
        SuspendLayout();
        try
        {
            var game = S(TjLayout.GameArea);
            _chrome.Scale = _ui;
            _chrome.Width = game.Width;
            if (_flash is not null) _flash.Bounds = game;
            if (_loginView is { } login)
            {
                login.Bounds = game;
                if (login.CoreWebView2 is { } core) _ = FitLoginZoomAsync(login, core);
            }
            if (_failPanel is not null)
            {
                _failPanel.Bounds = game;
                UiScaling.Apply(_failPanel, _ui);
            }
            if (_routineShield is not null) _routineShield.Bounds = game;
            var pageBounds = PageBounds();
            foreach (Control? page in new Control?[] { _appearance, _basicSettings, _battleAssist,
                _compactOther, _funPanel, _queryPanel })
                if (page is not null) page.Bounds = pageBounds;
            foreach (Control? page in new Control?[] { _petAssistant, _remodelPanel, _replayPanel })
                if (page is not null) page.Bounds = S(TjLayout.Content);
            _appearance.SetUiScale(_ui);
            _basicSettings.SetUiScale(_ui);
            _battleAssist.SetUiScale(_ui);
            _petAssistant.SetUiScale(_ui);
            _compactOther?.SetUiScale(_ui);
            _funPanel?.SetUiScale(_ui);
            _queryPanel?.SetUiScale(_ui);
            _remodelPanel?.SetUiScale(_ui);
            _replayPanel?.SetUiScale(_ui);

            UpdateNingguangScale();
            if (_sceneEdit is not null) _sceneEdit.Font = SceneEditorFont();
            if (_liveToggle is not null) _liveToggle.Font = UiFont.Pt(UiFont.DefaultFamily, 8.5f * _ui);
            ApplyToolbarFold();
            PlaceSceneEditor();
            UpdateEmergencyButton();
            _emergencyPopup?.SetUiScale(_ui);
            if (_floating is { IsDisposed: false }) _floating.SetUiScale(_ui);
            if (_broadcastForm is { IsDisposed: false }) _broadcastForm.SetUiScale(_ui);
            if (_replayReport is { IsDisposed: false }) _replayReport.SetUiScale(_ui);
            LayoutSideWindows();
            var work = Screen.FromControl(this).WorkingArea;
            Location = new Point(Math.Clamp(Left, work.Left, Math.Max(work.Left, work.Right - Width)),
                Math.Clamp(Top, work.Top, Math.Max(work.Top, work.Bottom - Height)));
        }
        finally { ResumeLayout(true); }
        Invalidate(true);
        _extSurface?.Invalidate(true);
    }
}
