using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using AvalonDock.Layout;
using OpenVisionLab.Wpf.Docking;

namespace OpenVisionLab.MachineStudio.View.Shell;

// 시안 r45DockMax "크게 보이기": 하단(또는 우측) 도크가 중앙 열의 80%를 차지하고 장면은 남은 20%로 줄어든다.
// [되돌리기]는 크게 보이기 전 크기로 돌아간다. ShellNavigationViewModel.IsDockMaximized는 작업 단계별 상태만 가지므로,
// 도킹 칸(AvalonDock) 크기는 여기서 바꾼다. 도킹 라이브러리는 SetPaneSize 공개 API만 쓴다.
public partial class ShellWindow
{
    // 작업 단계별로 크게 보이기 전 도크 칸 크기(하단·상단이면 높이, 좌우면 폭)와 그때의 위치. 항목이 있으면 그 단계는 크게 보이는 중이다.
    private readonly Dictionary<string, (DockSide Side, double Size)> _dockSizeBeforeMaximize = new(StringComparer.Ordinal);
    // 토스트는 같은 작업 단계에서 상태가 바뀔 때만 띄운다(단계 전환으로 값이 바뀌는 경우는 제외, 시안 R497 seen 맵).
    private readonly Dictionary<string, bool> _dockMaximizeNotified = new(StringComparer.Ordinal);
    private bool _dockMaximizeResizeHooked;
    private DispatcherOperation? _dockMaximizeRecheck;

    /// <summary>
    /// 지금 작업 단계의 IsDockMaximized를 도크 칸 크기에 반영한다. 크게 보이기면 칸을 중앙 열의 80%로 키우고,
    /// 아니면 기억해 둔 원래 크기로 되돌린다. 도크가 접혀 있으면 크기를 바꾸지 않고, 다음에 펼칠 때 다시 반영한다.
    /// </summary>
    private void ApplyDockMaximize(bool userToggled = false)
    {
        if (!_dockMaximizeResizeHooked)
        {
            _dockMaximizeResizeHooked = true;
            // 창 크기가 바뀌면 80%를 다시 잰다(시안 window resize → r45DockUI).
            WorkspaceDockHost.SizeChanged += (_, _) => ApplyDockMaximize();
        }
        if (_dockViewModel is not { } main || _activeDockWorkspace is not { } workspace) return;
        var navigation = main.Navigation;
        if (navigation.DockWorkspace != workspace) return;
        var id = workspace + ".evidence";
        var maximized = navigation.IsDockMaximized;
        if (userToggled && _dockMaximizeNotified.TryGetValue(workspace, out var shown) && shown != maximized)
            main.ShowToast(maximized
                ? OpenVisionLab.OpenVisionLanguageService.Tr("하단 패널을 크게 봅니다. 다시 누르면 되돌립니다.")
                : OpenVisionLab.OpenVisionLanguageService.Tr("하단 패널을 원래 크기로 되돌렸습니다."));
        _dockMaximizeNotified[workspace] = maximized;

        if (!WorkspaceDockHost.IsPaneVisible(id) || WorkspaceDockHost.GetPaneSide(id) is not { } side || EvidencePane(id) is not { } pane) return;
        var vertical = side is DockSide.Top or DockSide.Bottom;
        if (maximized)
        {
            // 크게 보이는 중에 도크를 하단 ↔ 우측으로 옮기면 새 자리의 크기를 되돌릴 크기로 기억한다.
            if (!_dockSizeBeforeMaximize.TryGetValue(workspace, out var remembered) || remembered.Side != side)
                _dockSizeBeforeMaximize[workspace] = (side, CurrentPaneSize(pane, vertical));
            if (MaximizedPaneSize(vertical) is { } target) WorkspaceDockHost.SetPaneSize(id, target);
            // 막 보이게 된 칸은 아직 배치 전이라 중앙 열 크기가 옛 값일 수 있다. 배치가 끝난 뒤 한 번 더 잰다.
            _dockMaximizeRecheck?.Abort();
            _dockMaximizeRecheck = Dispatcher.BeginInvoke(new Action(() =>
            {
                _dockMaximizeRecheck = null;
                if (_activeDockWorkspace == workspace && navigation.IsDockMaximized && WorkspaceDockHost.IsPaneVisible(id)
                    && WorkspaceDockHost.GetPaneSide(id) == side && MaximizedPaneSize(vertical) is { } settled)
                    WorkspaceDockHost.SetPaneSize(id, settled);
            }), DispatcherPriority.Loaded);
        }
        else if (_dockSizeBeforeMaximize.Remove(workspace, out var before) && before.Side == side && before.Size > 0)
        {
            WorkspaceDockHost.SetPaneSize(id, before.Size);
        }
    }

    private LayoutAnchorablePane? EvidencePane(string id) =>
        WorkspaceDockHost.Manager.Layout.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(tool => tool.ContentId == id)?.Parent as LayoutAnchorablePane;

    private double CurrentPaneSize(LayoutAnchorablePane pane, bool vertical)
    {
        var length = vertical ? pane.DockHeight : pane.Parent is LayoutAnchorablePaneGroup column ? column.DockWidth : pane.DockWidth;
        if (length.IsAbsolute && length.Value > 0) return length.Value;
        return vertical ? BottomEventJournalView.ActualHeight : BottomEventJournalView.ActualWidth;
    }

    // 시안: 하단은 중앙 영역 높이의 80%(최소 140), 우측은 max(250, 중앙 영역 폭의 80%). 중앙 영역은 장면 문서 칸과 도크 칸을 합친 크기다.
    // AvalonDock 모델의 실제 크기는 공개되어 있지 않아 화면 요소 크기로 잰다. 기본 배치에서 문서 · 하단 도크 묶음(중앙 열)은 도킹 호스트 높이를 다 쓴다.
    private double? MaximizedPaneSize(bool vertical)
    {
        if (vertical)
        {
            var height = WorkspaceDockHost.ActualHeight;
            return height > 0 ? Math.Max(140, Math.Floor(height * 0.8)) : null;
        }
        var width = SceneDocumentView.ActualWidth + (BottomEventJournalView.IsVisible ? BottomEventJournalView.ActualWidth : 0);
        return width > 0 ? Math.Max(250, Math.Floor(width * 0.8)) : null;
    }

    /// <summary>저장하는 배치에는 크게 보이기 전 크기를 남긴다. IsDockMaximized는 세션 동안만 기억하므로 다음 실행에서 80% 크기로 열리지 않게 한다.</summary>
    private string WithoutDockMaximize(string workspace, string layout)
    {
        if (!_dockSizeBeforeMaximize.TryGetValue(workspace, out var before) || before.Size <= 0) return layout;
        var xml = XDocument.Parse(layout);
        var tool = xml.Descendants("LayoutAnchorable").FirstOrDefault(e => (string?)e.Attribute("ContentId") == workspace + ".evidence");
        if (tool?.Parent is not { Name.LocalName: "LayoutAnchorablePane" } pane) return layout;
        var value = before.Size.ToString(CultureInfo.InvariantCulture);
        if (before.Side is DockSide.Top or DockSide.Bottom) pane.SetAttributeValue("DockHeight", value);
        else
        {
            pane.SetAttributeValue("DockWidth", value);
            if (pane.Parent is { Name.LocalName: "LayoutAnchorablePaneGroup" } column) column.SetAttributeValue("DockWidth", value);
        }
        return xml.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>배치를 기본값으로 되돌리면 크게 보이기도 끈다(ShellNavigationViewModel.ResetWorkspaceDock과 같은 규칙).</summary>
    private void ForgetDockMaximize(string workspace)
    {
        _dockSizeBeforeMaximize.Remove(workspace);
        _dockMaximizeNotified.Remove(workspace);
        if (_dockViewModel?.Navigation is { } navigation && navigation.DockWorkspace == workspace) navigation.IsDockMaximized = false;
    }
}
