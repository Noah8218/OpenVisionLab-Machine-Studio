using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 2. 시퀀스 편집 작업 공간: 흐름도 자리 · 3D 표면 · 공정 계획 복귀 줄. 장면 문서의 자리(sequence.workspace)에 들어가고,
/// 도킹 셸은 <see cref="ISequenceWorkspaceView"/>로 3D 표면과 흐름도를 떼어 칸으로 만든다.
/// </summary>
public sealed partial class SequenceWorkspaceView : UserControl, ISequenceWorkspaceView
{
    private MainViewModel? _main;

    public SequenceWorkspaceView()
    {
        InitializeComponent();
        // 좁은 3D 칸(시안 v24 기본 배치)에서 머리 글이 오른쪽 도구 막대([미니맵으로] 포함) 밑으로 들어가지 않게 남은 폭으로 줄바꿈한다.
        // 칸 폭은 표면(SequenceSceneSurface)에서 읽는다. 겹친 두 뷰포트(GL 3D · 2D) 중 숨은 쪽은 폭이 0이기 때문이다.
        void FitSequenceSceneHeader()
        {
            var width = SequenceSceneSurface.ActualWidth;
            if (width < 1) return;
            var tools = SequenceSceneTools.IsVisible ? SequenceSceneTools.ActualWidth + 26 : 20;
            SequenceSceneHeader.MaxWidth = Math.Max(140, Math.Min(width * 0.6, width - tools));
        }
        SequenceSceneSurface.SizeChanged += (_, _) => FitSequenceSceneHeader();
        SequenceSceneTools.SizeChanged += (_, _) => FitSequenceSceneHeader();
        DataContextChanged += (_, _) =>
        {
            if (_main is not null) _main.SequenceUnitFocusRequested -= OnSequenceUnitFocusRequested;
            _main = DataContext as MainViewModel;
            if (_main is not null) _main.SequenceUnitFocusRequested += OnSequenceUnitFocusRequested;
        };
    }

    Grid ISequenceWorkspaceView.Root => SequenceWorkspaceGrid;
    FrameworkElement ISequenceWorkspaceView.Surface => SequenceSceneSurface;
    FrameworkElement ISequenceWorkspaceView.Splitter => SequenceSceneStepsSplitter;
    FrameworkElement? ISequenceWorkspaceView.Flow => SequenceFlowEditor.Content as FrameworkElement;

    // 시안 v24(12차) 3D 번호의 연필 · 더블클릭: 번호 옆(오른쪽 → 왼쪽 → 아래 → 위)에 편집 칸을 띄운다. 3D 칸 안을 먼저 본다.
    private void OnSequenceSceneBadgeEditRequested(object? sender, SequenceStepEditRequest request)
    {
        if (Window.GetWindow(this) is not ShellWindow shell) return;
        shell.OpenSequenceStepEditor(request.StepId, shell.ToOverlay(SequenceSceneStepBadges, request.Bounds),
            shell.ToOverlay(SequenceSceneSurface, new Rect(SequenceSceneSurface.RenderSize)), sideFirst: true, SequenceSceneStepBadges);
    }

    // 시퀀스 유닛 항목: 장면 범위(ShowUnit)가 바뀐 뒤 바인딩이 반영되도록 한 박자 늦춰 선택된 장치들을 감싸는 범위로 옮긴다.
    private void OnSequenceUnitFocusRequested(object? sender, EventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
    {
        if (_main is null) return;
        // 보이는 장면(기울인 보기는 GL 3D, 평면 · GL 실패는 2D)만 옮긴다.
        IMachineSceneView scene = SequenceScene3DViewport.IsVisible ? SequenceScene3DViewport : SequenceSceneViewport;
        scene.CenterOnItems(_main.Layout.SelectedItems.Select(item => item.Id).ToArray());
    }));
}
