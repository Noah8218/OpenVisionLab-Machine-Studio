namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 시안 v24 S04 · S05(좁은 화면): 1. 장비 배치는 목록 | 속성 | 장면 세 열이라 창이 좁으면 장면이 최소 620 px보다 좁아진다.
/// 그때 목록 열과 [속성 | 장치 추가] 열을 왼쪽 접이 탭으로 접고(AvalonDock 자동 숨김), 탭을 누르면 장면 위에 겹쳐 뜬다.
/// 창이 다시 넓어지면 이 규칙이 접은 열만 원래 자리로 편다(사용자가 직접 접은 열은 그대로).
/// </summary>
public partial class ShellWindow
{
    private const double EquipmentSceneMinimumWidth = 620;
    private const double ActivityBarWidth = 40;
    private static readonly string[] EquipmentFoldPaneIds = ["equipment.explorer", "equipment.inspector"];
    private readonly HashSet<string> _narrowFoldedPanes = new(StringComparer.Ordinal);
    private bool _narrowFoldingEvaluated;

    /// <summary>시험 · 활동 막대용: 지금 좁은 창 때문에 장비 배치 열을 접어 두었는지.</summary>
    internal bool IsEquipmentNarrowFolded => _narrowFoldedPanes.Count > 0;

    private void ApplyNarrowEquipmentFolding()
    {
        if (!_dockingInitialized || _dockViewModel is not { } main || _activeDockWorkspace != "equipment" || ActualWidth <= 0) return;
        var navigation = main.Navigation;
        var listWidth = WorkspaceDockHost.IsPaneVisible("equipment.explorer") ? navigation.WorkspaceLeftWidth ?? CompactExplorerWidth("equipment") : 0;
        var propsWidth = navigation.WorkspaceInspectorWidth ?? EquipmentPropsColumnWidth;
        var sceneWidth = ActualWidth - (navigation.HasActivityBar ? ActivityBarWidth : 0) - listWidth - propsWidth;
        var fold = sceneWidth < EquipmentSceneMinimumWidth;
        if (fold)
        {
            foreach (var id in EquipmentFoldPaneIds)
            {
                if (!WorkspaceDockHost.IsPaneVisible(id) || WorkspaceDockHost.IsPaneAutoHidden(id)) continue;
                WorkspaceDockHost.SetPaneAutoHidden(id, true);
                if (WorkspaceDockHost.IsPaneAutoHidden(id)) _narrowFoldedPanes.Add(id);
            }
        }
        else
        {
            // 처음 판정할 때 넓으면, 지난번 좁은 창에서 접힌 채 저장된 배치도 편다.
            var targets = _narrowFoldingEvaluated ? _narrowFoldedPanes.ToArray() : EquipmentFoldPaneIds;
            foreach (var id in targets) WorkspaceDockHost.SetPaneAutoHidden(id, false);
            _narrowFoldedPanes.Clear();
        }
        _narrowFoldingEvaluated = true;
    }

    /// <summary>S05: 좁은 창에서 접힌 장비 배치 열을 장면 위에 겹쳐 연다(왼쪽 접이 탭을 누른 것과 같다).</summary>
    internal bool ShowFoldedEquipmentPane(string id) => WorkspaceDockHost.IsPaneAutoHidden(id) && WorkspaceDockHost.ShowAutoHiddenPane(id);
}
