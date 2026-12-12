using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Modules.Diagnostics.Timing;
using OpenVisionLab.MachineStudio.View.Diagnostics;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics;

/// <summary>
/// 진단 모듈. 하단 패널(사건 · 요청 · 알람 · 스텝 표 · 라이브 I/O), 알람 띠, 타이밍 차트를 더한다.
/// 모듈이 없으면 셸은 하단 패널과 알람 띠를 만들지 않고, 멈춘 이유를 상태 줄과 문제 목록에 한 줄로 보인다.
/// </summary>
public sealed class DiagnosticsModule : IMachineModule
{
    // 도크와 셸이 같은 화면을 조회한다. 차트를 닫으면 화면을 즉시 놓고, 모듈이 차트의 수명을 늘리지 않게 한다.
    private static readonly ConditionalWeakTable<TimingChartViewModel, TimingChartView> TimingViews = new();

    public static ICommand ShowStepTemplateCommand { get; } = new RelayCommand(source =>
    {
        if (source is FrameworkElement element) MachineModules.Current.Get<ISequenceEditingShellModule>()?.ShowStepTemplateDialog(element);
    });

    public string Id => "openvisionlab.diagnostics";
    public string DisplayNameKey => "Module.Diagnostics.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IStudioTimingChartContribution>(new TimingChartContribution());
        registry.Add<IDiagnosticsShellModule>(new Shell());
        registry.Add<IShellViews>(new Views());
    }

    internal static FrameworkElement TimingChartViewFor(TimingChartViewModel chart) =>
        TimingViews.GetValue(chart, static model =>
        {
            // WPF resolves the chart theme's pack URI before any chart control has necessarily been created.
            using var scope = AssemblyLoadContext.EnterContextualReflection(typeof(DiagnosticsModule).Assembly);
            return new TimingChartView { DataContext = model };
        });

    internal static void ReleaseTimingChartView(TimingChartViewModel chart) => TimingViews.Remove(chart);

    private sealed class TimingChartContribution : IStudioTimingChartContribution
    {
        public IStudioTimingChart Create(IStudioHost host) => new TimingChartViewModel(host, () => SelectTraceSavePath(host.OwnerWindow));

        private static string? SelectTraceSavePath(Window? owner)
        {
            var dialog = new SaveFileDialog
            {
                Title = OpenVisionLanguageService.T("Seq.Trace.SaveJson"),
                Filter = "JSON (*.json)|*.json",
                DefaultExt = ".json",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = "timing-trace.json",
            };
            var saved = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            return saved == true ? dialog.FileName : null;
        }
    }

    private sealed class Views : IShellViews
    {
        public FrameworkElement? CreateView(string slot) => slot switch
        {
            "diagnostics.journal" => new EventJournalView(),
            "shell.alarms" => new RuntimeAlarmBandView(),
            "shell.external-trigger" => new ExternalTriggerBandView(),
            _ => null
        };
    }

    private sealed class Shell : IDiagnosticsShellModule
    {
        public DeviceStepMatrixViewModel CreateDeviceStepMatrix() => new DeviceStepTableViewModel();

        public IExternalTriggerBand CreateExternalTriggerBand(MainViewModel main, Func<OpenVisionLab.Machine.Simulation.Commands.SimulationCommand, Task> send, Func<bool> isEditLocked, Func<bool, bool> setAutoTrigger) =>
            new ExternalTriggerBandViewModel(main.RuntimeDebugger, () => main.CurrentProject, send, isEditLocked, setAutoTrigger);

        public RuntimeAlarmBandViewModel CreateAlarmBand(MainViewModel main, ICommand navigateToCause) => new AlarmBandViewModel(main.RuntimeDebugger, () => main.CurrentProject, () => navigateToCause,
            getConditions: () => main.FaultManager?.VisionConditions,
            getConditionsAtRunStart: () => main._visionConditionsAtRunStart,
            openIntegration: main.OpenCameraIntegrationSettings,
            showToast: text => main.ShowToast(text),
            canSwitchToBuiltIn: () => main.IsSceneEditable && !main.IsEditLockedByRun,
            switchToBuiltIn: main.TryUseBuiltInInspection,
            applyFix: main.TryApplyCurrentAlarmFix,
            fixBlock: () => main.IsRunning ? RunCheckFixBlock.Running : main.IsSceneEditable && !main.IsEditLockedByRun ? RunCheckFixBlock.None : RunCheckFixBlock.EditLocked,
            getLatestRequest: cameraId => main.InspectionLink?.LatestRequest(cameraId),
            openLiveIo: () => main.Navigation.OpenLiveIoPanelCommand.Execute(null),
            // 알람 띠의 첫 원인 줄 · [이상 조건 끄기]: 엔진에 걸린 이상 조건과 이상 조건 띠의 [모두 해제]와 같은 명령.
            getFaultConditions: () => main.FaultManager.ActiveFaultDetails,
            clearFaultConditions: () => { if (main.FaultManager?.QuickClearAllCommand.CanExecute(null) == true) main.FaultManager.QuickClearAllCommand.Execute(null); },
            // [알람 초기화]: 알람 정지 상태에서 엔진 상태를 초기화한다(Ctrl+Shift+R과 같은 [초기화] 명령).
            canResetAlarm: () => main.IsAlarmStopped && main.ResetCommand.CanExecute(null),
            resetAlarm: () =>
            {
                if (!main.ResetCommand.CanExecute(null)) return;
                main.ResetCommand.Execute(null);
                // 초기화하면 알람이 풀리므로 지난 알람 띠를 닫는다(띠는 디버거의 마지막 알람 위치를 본다).
                main.RuntimeDebugger.ClearSequenceError();
            },
            getProductRunNumber: () => main.SceneProductRunNumber);
    }
}
