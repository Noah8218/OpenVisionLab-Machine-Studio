using System.ComponentModel;
using System.Windows.Input;
using OpenVisionLab.Localization;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics;

/// <summary>
/// spec5 R5ZD1: 외부 트리거 입력을 기다리는 동안(레시피가 직접 보내기) 화면 위에 뜨는 대기 띠(#r5zdWait)의 표시 상태와 단추.
/// 표시 조건: RuntimeDebuggerViewModel.WaitingTriggerInputId가 있고 project.Simulation.AutoTrigger가 false(직접 보내기)일 때.
/// [트리거 입력 보내기]는 그 입력을 라이브 I/O 강제 ON으로 보낸다(엔진 틱 안의 SendTriggerInput은 VM이 부를 수 없다). 강제는 라이브 I/O에서 풀 때까지 남는다.
/// [자동으로 보내기]는 셸의 자동 트리거 설정(레시피 수정 1건, 실행 확인 창과 같은 동작)을 부른다.
/// </summary>
public sealed class ExternalTriggerBandViewModel : OpenVisionLab.MachineStudio.ViewModel.ViewModelBase, IExternalTriggerBand
{
    private readonly RuntimeDebuggerViewModel _debugger;
    private readonly Func<MachineProjectDocument> _getProject;
    private readonly Func<SimulationCommand, Task> _send;
    private readonly Func<bool> _isEditLocked;
    private readonly Func<bool, bool> _setAutoTrigger;

    internal ExternalTriggerBandViewModel(
        RuntimeDebuggerViewModel debugger,
        Func<MachineProjectDocument> getProject,
        Func<SimulationCommand, Task> send,
        Func<bool> isEditLocked,
        Func<bool, bool> setAutoTrigger)
    {
        _debugger = debugger ?? throw new ArgumentNullException(nameof(debugger));
        _getProject = getProject ?? throw new ArgumentNullException(nameof(getProject));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _isEditLocked = isEditLocked ?? throw new ArgumentNullException(nameof(isEditLocked));
        _setAutoTrigger = setAutoTrigger ?? throw new ArgumentNullException(nameof(setAutoTrigger));
        SendTriggerCommand = new RelayCommand(_ => _ = SendTriggerAsync());
        SwitchToAutoCommand = new RelayCommand(_ => _setAutoTrigger(true));
        _debugger.PropertyChanged += OnDebuggerPropertyChanged;
        // VM 수명이 앱 전체라 구독 해제는 두지 않는다.
    }

    public ICommand SendTriggerCommand { get; }
    public ICommand SwitchToAutoCommand { get; }

    public bool IsVisible => _debugger.WaitingTriggerInputId is not null && _getProject().Simulation.AutoTrigger == false;

    public string TitleText => OpenVisionLanguageService.T("R5ZD1.BandTitle").Replace("{0}", SignalName());

    /// <summary>[자동으로 보내기]가 막힌 이유(편집 잠금)나 평소 설명. 막혔을 때 툴팁이 이유를 보여 준다.</summary>
    public string SwitchToAutoTip => _isEditLocked() ? OpenVisionLanguageService.T("Shell.EditLockedToast") : OpenVisionLanguageService.T("R5ZD1.SendAutoTip");

    /// <summary>편집 잠금이나 프로젝트 변경 뒤 표시를 다시 계산한다.</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(TitleText));
        OnPropertyChanged(nameof(SwitchToAutoTip));
    }

    private string SignalName()
    {
        var id = _debugger.WaitingTriggerInputId;
        return _getProject().Channels.FirstOrDefault(channel => channel.Id == id)?.Name ?? id ?? string.Empty;
    }

    private async Task SendTriggerAsync()
    {
        if (_debugger.WaitingTriggerInputId is not { } id) return;
        await _send(new SetVirtualInputForceCommand(id, true));
    }

    private void OnDebuggerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RuntimeDebuggerViewModel.WaitingTriggerInputId)) Refresh();
    }
}
