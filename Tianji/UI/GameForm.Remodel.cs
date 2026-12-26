using Tianji.Core.Combat;

namespace Tianji.UI;

/// <summary>
/// </summary>
public sealed partial class GameForm
{
    private RemodelPanel? _remodelPanel;
    private RemodelConfig? _remodel;
    private RemodelConfig LoadRemodel() => _remodel ??= RemodelConfig.Load();

    private void EnsureRemodelPanel()
    {
        if (_remodelPanel is not null) return;
        _remodelPanel = new RemodelPanel(LoadRemodel(), () => _battle?.Catalog, SetStatus)
        {
            Bounds = S(TjLayout.Content),
            Visible = false,
        };
        _remodelPanel.SetUiScale(_ui);
        _remodelPanel.Changed += cfg =>
        {
            _remodel = cfg;
        };
        BottomHost.Controls.Add(_remodelPanel);   // 平行视界下在拓展窗
    }


    private void ShowRemodelTab(bool show)
    {
        if (show) EnsureRemodelPanel();
        if (_remodelPanel is null) return;
        _remodelPanel.Visible = show;
        if (show) _remodelPanel.BringToFront();
    }
}
