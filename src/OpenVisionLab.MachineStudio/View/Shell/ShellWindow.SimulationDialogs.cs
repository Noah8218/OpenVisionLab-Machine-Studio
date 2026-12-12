using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Simulation;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class ShellWindow
{
    private MainViewModel? _simulationDialogsViewModel;
    private bool _simulationDialogsHooked;
    private IDisposable? _runToolsLink;
    private Action? _endCaptureConditionEntry;

    // 뷰모델은 Window를 모르므로 시뮬레이션 새 창(시안 101 · 106 · 107)의 띄우기를 DataContext가 정해질 때 여기서 채운다(AttachImageSetDialogs와 같은 방식).
    private void AttachSimulationDialogs(MainViewModel? viewModel)
    {
        DetachSimulationBodyScreens(_simulationDialogsViewModel);
        _simulationDialogsViewModel = viewModel;
        if (!_simulationDialogsHooked)
        {
            _simulationDialogsHooked = true;
            Closed += (_, _) => DetachSimulationBodyScreens(_simulationDialogsViewModel);
        }

        if (viewModel is null) return;
        _runToolsLink = viewModel._runTools?.AttachWindow(this, () => ShellScale.GetScale(ActualWidth, ActualHeight));
        // 촬영 조건 편집은 조건 모듈에 있다. 없으면 이미지 세트의 [촬영 조건으로 더하기]도 없다.
        viewModel.ShowCaptureConditionEditor = viewModel.MaterialFlowSettings.CaptureConditionEditor is null ? null : () => OpenCaptureConditionsFromImageSet(viewModel);
        // 이미지 세트 모듈의 화면은 새 창이 아니라 본문 화면이다. 열기 요청이 오면 본문을 덮어 보여 준다.
        if (viewModel.ImageTools is not { } tools) return;
        SimulationBodyScreens.Children.Add(tools.CreateView());
        tools.ScreenRequested += ShowSimulationBodyScreen;
    }

    // DataContext가 바뀌면 이전 뷰모델의 이벤트를 풀어 옛 인스턴스가 창을 계속 붙잡지 않게 한다.
    private void DetachSimulationBodyScreens(MainViewModel? viewModel)
    {
        _endCaptureConditionEntry?.Invoke();
        _runToolsLink?.Dispose();
        _runToolsLink = null;
        if (viewModel is null) return;
        viewModel.ShowCaptureConditionEditor = null;
        if (viewModel.ImageTools is not { } tools) return;
        tools.ScreenRequested -= ShowSimulationBodyScreen;
        tools.DetachView();
        SimulationBodyScreens.Children.Clear();
        SimulationBodyScreens.Visibility = Visibility.Collapsed;
    }

    private void OpenCaptureConditionsFromImageSet(MainViewModel main)
    {
        if (main.MaterialFlowSettings.CaptureConditionEditor is not { } owner) return;
        var project = main.CurrentProject;
        if (SceneDocumentView.ExperimentWorkspace.Content is not IExperimentWorkspace workspace) return;
        var navigation = main.Navigation;
        workspace.AddConditionWhenReady(owner, project, () =>
            ReferenceEquals(_simulationDialogsViewModel, main) && ReferenceEquals(main.CurrentProject, project) &&
            !SimulationBodyScreens.IsVisible && navigation.IsSimulationOverviewWorkspace &&
            navigation.SelectedSimulationConditionsTabIndex == ShellNavigationViewModel.SimulationAdvancedConditionsTab &&
            navigation.SelectedExperimentTabIndex == 0 && navigation.SelectedExperimentCaptureSectionIndex == 3 &&
            owner.CanAdd, () => BeginCaptureConditionEntry(main, workspace));
        navigation.OpenSimulationConditions(ShellNavigationViewModel.SimulationAdvancedConditionsTab);
        if (!navigation.IsSimulationOverviewWorkspace) return;
        navigation.SelectedExperimentTabIndex = 0;
        navigation.SelectedExperimentCaptureSectionIndex = 3;
        ShowSimulationBodyScreen(StudioImageScreen.None);
    }

    private void BeginCaptureConditionEntry(MainViewModel main, IExperimentWorkspace workspace)
    {
        if (_endCaptureConditionEntry is not null) return;

        var navigation = main.Navigation;
        if (main.MaterialFlowSettings.CaptureConditionEditor is not { } owner) return;
        var project = main.CurrentProject;
        var wasExpanded = navigation.IsEvidenceExpanded;
        var originalTab = navigation.SelectedEquipmentEvidenceTabIndex;
        var restoreDock = true;
        navigation.IsEvidenceExpanded = false;
        workspace.BeginImageSetConditionEntry();
        _endCaptureConditionEntry = EndEntry;
        navigation.PropertyChanged += OnNavigationChanged;
        main.PropertyChanged += OnDocumentChanged;
        owner.PropertyChanged += OnConditionChanged;

        void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!navigation.IsSimulationOverviewWorkspace || navigation.SelectedSimulationConditionsTabIndex != ShellNavigationViewModel.SimulationAdvancedConditionsTab ||
                navigation.SelectedExperimentTabIndex != 0 || navigation.SelectedExperimentCaptureSectionIndex != 3)
            {
                EndEntry();
            }
            else if (e.PropertyName is nameof(navigation.IsEvidenceExpanded) or nameof(navigation.SelectedEquipmentEvidenceTabIndex)
                or nameof(navigation.IsDockMaximized) or nameof(navigation.IsDockRight))
            {
                restoreDock = false;
            }
        }

        void OnDocumentChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!ReferenceEquals(main.CurrentProject, project)) EndEntry();
        }

        void OnConditionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(owner.StatusText) && !string.IsNullOrEmpty(owner.StatusText)) EndEntry();
        }

        void EndEntry()
        {
            _endCaptureConditionEntry = null;
            navigation.PropertyChanged -= OnNavigationChanged;
            main.PropertyChanged -= OnDocumentChanged;
            owner.PropertyChanged -= OnConditionChanged;
            workspace.EndImageSetConditionEntry();
            // Restore before the destination stage applies its own dock policy.
            if (!restoreDock || navigation.IsSceneFullscreen) return;
            navigation.SelectedEquipmentEvidenceTabIndex = originalTab;
            navigation.IsEvidenceExpanded = wasExpanded;
        }
    }

    private void ShowSimulationBodyScreen(StudioImageScreen screen)
    {
        if (screen == StudioImageScreen.LineBuffer) _endCaptureConditionEntry?.Invoke();
        SimulationBodyScreens.Visibility = screen == StudioImageScreen.None ? Visibility.Collapsed : Visibility.Visible;
    }
}
