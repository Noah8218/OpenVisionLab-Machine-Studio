using System.Windows;
using System.Windows.Controls;
using OpenVisionLab.MachineStudio.View.Mmi;
using OpenVisionLab.MachineStudio.View.Startup;

namespace OpenVisionLab.MachineStudio.View.Simulation;

public partial class SimulationIntegrationWorkspaceView : UserControl
{
    public SimulationIntegrationWorkspaceView()
    {
        InitializeComponent();
        // 3단계 비전 화면은 셸 생성 시간의 큰 몫(2026-12-06 측정 약 0.4~0.5 s)이고 첫 화면에는 보이지 않는다.
        // 앱 시작 중에는 처음 보이거나 처음 꺼낼 때(EnsureContent) 만들고, 아니면 첫 화면이 그려진 뒤 유휴 시간에 만든다.
        // 시작 구간 밖(시험 · 나중에 만든 셸)에서는 예전처럼 바로 만든다.
        if (!StartupDeferredContent.TryDefer(() => EnsureContent()))
        {
            EnsureContent();
            return;
        }
        IsVisibleChanged += OnFirstVisible;
    }

    /// <summary>비전 화면을 돌려준다. 아직 만들지 않았으면 지금 만든다(UI 스레드).</summary>
    internal MmiOperatorLayoutView EnsureContent()
    {
        if (Content is MmiOperatorLayoutView existing) return existing;
        IsVisibleChanged -= OnFirstVisible;
        var view = new MmiOperatorLayoutView { Margin = new Thickness(0) };
        Content = view;
        return view;
    }

    private void OnFirstVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) EnsureContent();
    }
}
