using OpenVisionLab.Machine.Extensibility;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.IO.Channels;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal readonly record struct LiveIoTag(int Order, string ChannelCode, string PartName, string? Point, string? RoleKey, string? UnitId = null);

public sealed class DigitalIoSignalItemViewModel : ViewModelBase
{
    private bool _value;
    private bool _nominalValue;
    private bool? _overrideValue;
    private bool _isFaulted;
    private LiveIoTag? _liveIoTag;
    private string? _screenName;

    internal DigitalIoSignalItemViewModel(
        string id,
        string name,
        ChannelKind kind,
        string channelText = DigitalIoCommissioningViewModel.NoChannelText)
    {
        Id = id;
        Name = name;
        Kind = kind;
        ChannelText = channelText;
    }

    // A4 #130: 표의 "채널" 열. DI-nn / DO-nn, 보드 채널에 없는 신호는 "—".
    public string ChannelText { get; private set; }
    public int LiveIoOrder { get; private set; }
    public string LiveIoChannelText => _liveIoTag?.Point is { } point ? $"{ChannelText}.{point}" : ChannelText;

    internal void SetChannelText(string value)
    {
        if (ChannelText != value)
        {
            ChannelText = value;
            OnPropertyChanged(nameof(ChannelText));
            OnPropertyChanged(nameof(DisplayName));
        }
    }

    internal void ApplyLiveIoTag(LiveIoTag? tag, int fallbackOrder, string? screenName = null)
    {
        int order = tag?.Order ?? fallbackOrder;
        if (LiveIoOrder != order)
        {
            LiveIoOrder = order;
            OnPropertyChanged(nameof(LiveIoOrder));
        }
        if (_screenName != screenName)
        {
            _screenName = screenName;
            OnPropertyChanged(nameof(SecondaryName));
            OnPropertyChanged(nameof(DisplayName));
        }
        if (_liveIoTag == tag) return;

        _liveIoTag = tag;
        SetChannelText(tag?.ChannelCode ?? DigitalIoCommissioningViewModel.NoChannelText);
        OnPropertyChanged(nameof(LiveIoChannelText));
        OnPropertyChanged(nameof(SecondaryName));
        OnPropertyChanged(nameof(DisplayName));
    }

    public string Id { get; }
    public string Name { get; }
    public ChannelKind Kind { get; }
    public bool IsInput => Kind == ChannelKind.DigitalInput;
    public string DisplayName => SecondaryName is { Length: > 0 } name ? name : LiveIoChannelText;
    // 역할 규칙이 없는 신호(로봇 · 축 · 회전 테이블)는 채널 화면 이름(ScreenNames.ChannelName, 영어 뒤쪽 말은 현재 언어)을 쓴다. 레시피를 모르면 저장 이름이다.
    public string SecondaryName => _liveIoTag is { PartName.Length: > 0, RoleKey: { } role } tag
        ? $"{tag.PartName} · {OpenVisionLanguageService.T(role)}"
        : string.IsNullOrWhiteSpace(Name) || Name == Id ? string.Empty : string.IsNullOrWhiteSpace(_screenName) ? Name : _screenName;
    public bool Value => _value;
    public bool NominalValue => _nominalValue;
    public bool? OverrideValue => _overrideValue;
    public bool IsFaulted => _isFaulted;
    public string KindText => OpenVisionLanguageService.T(
        IsInput ? "Io.DigitalInput" : "Io.DigitalOutput");
    public string DirectionText => OpenVisionLanguageService.T(IsInput ? "Io.DirectionIn" : "Io.DirectionOut");
    public string ValueText => FormatSignal(OverrideValue ?? Value);
    // A4 #135: 표의 강제 세그먼트(해제·ON·OFF)가 행 단위로 상태를 읽는다.
    public bool CanForce => IsInput && !IsFaulted;
    public bool IsForceReleased => OverrideValue is null;
    public bool IsForcedOn => OverrideValue == true;
    public bool IsForcedOff => OverrideValue == false;
    public string ForceText => IsFaulted
        ? OpenVisionLanguageService.T("Io.FaultOverride")
        : OverrideValue switch
        {
            true => OpenVisionLanguageService.T("Io.ForcedOn"),
            false => OpenVisionLanguageService.T("Io.ForcedOff"),
            null => OpenVisionLanguageService.T("Io.ForceReleased")
        };

    internal void Apply(DigitalSignalSnapshot signal, bool isFaulted)
        => Apply(signal, isFaulted, signal.OverrideValue);

    internal void Apply(DigitalSignalSnapshot signal, bool isFaulted, bool? effectiveOverride)
    {
        if (_value != signal.Value)
        {
            _value = signal.Value;
            OnPropertyChanged(nameof(Value));
            OnPropertyChanged(nameof(ValueText));
        }
        if (_nominalValue != signal.NominalValue)
        {
            _nominalValue = signal.NominalValue;
            OnPropertyChanged(nameof(NominalValue));
        }
        SetOverride(effectiveOverride);
        if (_isFaulted != isFaulted)
        {
            _isFaulted = isFaulted;
            OnPropertyChanged(nameof(IsFaulted));
            OnPropertyChanged(nameof(CanForce));
            OnPropertyChanged(nameof(ForceText));
        }
    }

    internal void SetOverride(bool? value)
    {
        if (_overrideValue != value)
        {
            _overrideValue = value;
            OnPropertyChanged(nameof(OverrideValue));
            OnPropertyChanged(nameof(ValueText));
            OnPropertyChanged(nameof(IsForceReleased));
            OnPropertyChanged(nameof(IsForcedOn));
            OnPropertyChanged(nameof(IsForcedOff));
            OnPropertyChanged(nameof(ForceText));
        }
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(DirectionText));
        OnPropertyChanged(nameof(SecondaryName));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(ForceText));
    }

    private static string FormatSignal(bool value) => OpenVisionLanguageService.T(
        value ? "Shell.SignalOn" : "Shell.SignalOff");
}

public sealed class DigitalIoCommissioningViewModel : ViewModelBase, IDisposable
{
    private readonly Func<SimulationCommand, Task<SimulationCommandResult>> _dispatch;
    private DigitalIoSignalItemViewModel? _selectedSignal;
    private SimulationRunMode _runMode;
    private SimulationControlOwner _controlOwner = SimulationControlOwner.Definition;
    private long _signalRevision;
    private string? _projectId;
    private long _runtimeGeneration;
    private long _forceEditVersion;
    private bool _automaticRunActive;
    private bool _sequenceRunActive;
    private IReadOnlyList<string> _recoverySignalIds = Array.Empty<string>();
    private bool _isEnabled;
    private bool _isOperationPending;
    private ICommand? _startManualControlCommand;
    private ICommand? _forceOnCommand;
    private ICommand? _forceOffCommand;
    private ICommand? _clearForceCommand;
    private ICommand? _clearAllForcesCommand;
    private ICommand? _forceRowOnCommand;
    private ICommand? _forceRowOffCommand;
    private ICommand? _clearRowForceCommand;
    private int _disposed;

    public DigitalIoCommissioningViewModel(
        Func<SimulationCommand, Task<SimulationCommandResult>> dispatch)
    {
        _dispatch = dispatch ?? throw new ArgumentNullException(nameof(dispatch));
    }

    internal const string NoChannelText = "—";

    internal Func<MachineProjectDocument>? ProjectLookup { get; set; }
    // 레시피 판(제자리 변경 포함 편집마다 오른다). 주면 레시피 객체 · 판 · 언어가 지난 스냅샷 적용 때와 같을 때
    // 라이브 I/O 태그 사전을 다시 만들지 않는다. 없으면 예전처럼 스냅샷마다 다시 만든다.
    internal Func<long>? RevisionLookup { get; set; }
    internal Action<string, string, Action>? ForceToastActionNotifier { get; set; }

    // 스냅샷 적용(_applySnapshotGate 안)에서만 읽고 쓴다. 사전은 읽기만 하므로 다음 적용에 그대로 넘긴다.
    private Dictionary<string, LiveIoTag>? _liveIoTags;
    private MachineProjectDocument? _liveIoTagsProject;
    private long _liveIoTagsRevision;
    private OpenVisionLanguage _liveIoTagsLanguage;

    private Dictionary<string, string>? _liveIoNames;

    // 태그와 같은 판 · 언어 조건으로 채널 화면 이름(ScreenNames.ChannelName)도 다시 만든다.
    private (Dictionary<string, LiveIoTag> Tags, Dictionary<string, string> Names) GetLiveIoTags(MachineProjectDocument project)
    {
        if (RevisionLookup is not { } getRevision)
            return (BuildLiveIoTags(project), BuildLiveIoNames(project));
        long revision = getRevision();
        var language = OpenVisionLanguageService.CurrentLanguage;
        if (_liveIoTags is { } cached && _liveIoNames is { } cachedNames && ReferenceEquals(_liveIoTagsProject, project)
            && _liveIoTagsRevision == revision && _liveIoTagsLanguage == language)
            return (cached, cachedNames);
        _liveIoTags = BuildLiveIoTags(project);
        _liveIoNames = BuildLiveIoNames(project);
        _liveIoTagsProject = project;
        _liveIoTagsRevision = revision;
        _liveIoTagsLanguage = language;
        return (_liveIoTags, _liveIoNames);
    }

    private static Dictionary<string, string> BuildLiveIoNames(MachineProjectDocument project)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var channel in project.Channels)
            if (!string.IsNullOrEmpty(channel.Id) && ScreenNames.ChannelName(project, channel.Id) is { Length: > 0 } name)
                names.TryAdd(channel.Id, name);
        return names;
    }

    internal static IReadOnlyDictionary<string, string> BuildChannelCodes(MachineProjectDocument project)
    {
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = IoChannelAddressing.Assign(project);
        foreach (var entry in entries)
        {
            codes.TryAdd(
                IoChannelAddressing.SignalId(entry.Component, entry.Device),
                FormatChannelCode(entry));
        }
        foreach (var tag in BuildLiveIoTags(project, entries)) codes.TryAdd(tag.Key, tag.Value.ChannelCode);
        return codes;
    }

    private static string FormatChannelCode(IoChannelAddressing.Entry entry) =>
        (entry.Direction == IoDirection.Input ? "DI" : "DO") + "-" + entry.Address.ToString("00", CultureInfo.InvariantCulture);

    // 라이브 표는 레시피 부품 순서의 보드 신호를 먼저 표시한다. 연결할 수 없는 신호도 원래 ID순으로 표시한다.
    internal static Dictionary<string, LiveIoTag> BuildLiveIoTags(MachineProjectDocument project) =>
        BuildLiveIoTags(project, IoChannelAddressing.Assign(project));

    private static Dictionary<string, LiveIoTag> BuildLiveIoTags(MachineProjectDocument project, IReadOnlyList<IoChannelAddressing.Entry> entries)
    {
        var tags = new Dictionary<string, LiveIoTag>(StringComparer.Ordinal);
        var inputCodes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries.Where(entry => entry.Direction == IoDirection.Input))
        {
            IEnumerable<string> signalIds = entry.Component.Kind == LayoutComponentKind.DigitalIo ? entry.Device.ChannelIds
                : [IoChannelAddressing.SignalId(entry.Component, entry.Device)];
            foreach (var signalId in signalIds) inputCodes.TryAdd(signalId, FormatChannelCode(entry));
        }
        int nextInput = entries.Where(entry => entry.Direction == IoDirection.Input).Select(entry => entry.Address).DefaultIfEmpty(-1).Max() + 1;
        string? InputCode(string signalId)
        {
            if (string.IsNullOrWhiteSpace(signalId)) return null;
            if (!inputCodes.TryGetValue(signalId, out var code))
                inputCodes[signalId] = code = "DI-" + (nextInput++).ToString("00", CultureInfo.InvariantCulture);
            return code;
        }
        foreach (var entry in entries)
        {
            string name = !string.IsNullOrWhiteSpace(entry.Component.Name) ? entry.Component.Name : entry.Device.Name;
            void Add(string? signalId, string? point, string? roleKey, string? channelCode = null)
            {
                if (string.IsNullOrWhiteSpace(signalId)) return;
                if (!tags.TryAdd(signalId, new LiveIoTag(tags.Count, channelCode ?? FormatChannelCode(entry), name, point, roleKey, entry.Component.UnitId)))
                {
                    var existing = tags[signalId];
                    if (existing.PartName != name || existing.Point != point)
                        tags[signalId] = existing with { PartName = string.Empty, Point = existing.Point == point ? point : null };
                    if (existing.UnitId != entry.Component.UnitId)
                        tags[signalId] = tags[signalId] with { UnitId = null };
                }
            }
            if (entry.Component.Kind == LayoutComponentKind.DigitalIo)
            {
                foreach (string signalId in entry.Device.ChannelIds)
                    Add(signalId, signalId[(signalId.LastIndexOf('.') + 1)..],
                        project.Channels.FirstOrDefault(channel => channel.Id == signalId)?.Kind == ChannelKind.DigitalInput
                            ? "Seq.SignalLabel.Input" : "Seq.SignalLabel.Output");
                continue;
            }
            string id = IoChannelAddressing.SignalId(entry.Component, entry.Device);
            (string? point, string? roleKey) = entry.Component.Kind switch
            {
                LayoutComponentKind.Conveyor when entry.Device.Conveyor?.RunCommandChannelId == id => ("run", "Seq.SignalLabel.Run"),
                LayoutComponentKind.DigitalSensor when entry.Device.Sensor?.OutputChannelId == id => ("det", "Seq.SignalLabel.Detect"),
                LayoutComponentKind.PneumaticCylinder when entry.Device.Cylinder?.ExtendCommandChannelId == id => ("ext", "Seq.SignalLabel.CylinderExtend"),
                _ => (null, null),
            };
            Add(id, point, roleKey);
            if (entry.Component.Kind == LayoutComponentKind.PneumaticCylinder && entry.Device.Cylinder is { } cylinder)
            {
                Add(cylinder.ExtendedSensorChannelId, null, "Seq.SignalLabel.Extended", InputCode(cylinder.ExtendedSensorChannelId));
                Add(cylinder.RetractedSensorChannelId, null, "Seq.SignalLabel.Retracted", InputCode(cylinder.RetractedSensorChannelId));
            }
        }
        foreach (var channel in project.Channels)
        {
            if (channel.Kind != ChannelKind.DigitalInput || string.IsNullOrWhiteSpace(channel.Id) || tags.ContainsKey(channel.Id)) continue;
            tags.Add(channel.Id, new LiveIoTag(tags.Count, InputCode(channel.Id)!, channel.Name, null, null));
        }
        return tags;
    }

    public ObservableCollection<DigitalIoSignalItemViewModel> Signals { get; } = new();

    public DigitalIoSignalItemViewModel? SelectedSignal
    {
        get => _selectedSignal;
        set
        {
            if (!IsDisposed && SetProperty(ref _selectedSignal, value))
            {
                _forceRejectionKey = null;
                NotifySelectionChanged();
            }
        }
    }

    public bool HasSignals => Signals.Count > 0;
    public bool HasSelectedSignal => SelectedSignal is not null;
    public bool IsSelectedInput => SelectedSignal?.IsInput == true;
    public bool IsSelectedFaulted => SelectedSignal?.IsFaulted == true;
    public string SelectedValueText => SelectedSignal?.ValueText
        ?? OpenVisionLanguageService.T("Shell.NotConfigured");
    public string SelectedNominalValueText => SelectedSignal is null
        ? OpenVisionLanguageService.T("Shell.NotConfigured")
        : OpenVisionLanguageService.T(
            SelectedSignal.NominalValue ? "Shell.SignalOn" : "Shell.SignalOff");
    public string SelectedForceText => SelectedSignal?.ForceText
        ?? OpenVisionLanguageService.T("Shell.NotConfigured");
    public string ControlOwnerText => OpenVisionLanguageService.T(
        $"Shell.ControlOwnerLabel.{_controlOwner}",
        _controlOwner.ToString(),
        _controlOwner.ToString());
    public string SignalRevisionText => _signalRevision.ToString(CultureInfo.InvariantCulture);
    public string OperationHintText => GetOperationHintText();
    public bool CanForceOn => CanForceSelected()
        && SelectedSignal?.OverrideValue != true;
    public bool CanForceOff => CanForceSelected()
        && SelectedSignal?.OverrideValue != false;
    public bool CanClearForce => CanForceSelected()
        && SelectedSignal?.OverrideValue.HasValue == true;
    public int ForcedCount => Signals.Count(signal => signal.OverrideValue.HasValue);
    public string ForcedCountText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Io.ForcedCountFormat"),
        ForcedCount);
    public bool HasForced => ForcedCount > 0;
    // 단일 해제(CanForceSelected)와 같은 정책: 소유자와 무관, 장애 신호는 제외.
    public bool CanClearAllForces => !IsDisposed
        && IsEnabled
        && !IsOperationPending
        && Signals.Any(signal => signal.IsInput && signal.OverrideValue.HasValue && !signal.IsFaulted);

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetEnabled(value, invalidateCommands: true);
    }

    internal void SetEnabled(bool value, bool invalidateCommands)
    {
        if (!IsDisposed && SetProperty(ref _isEnabled, value))
        {
            if (!value) _forceEditVersion++;
            NotifySelectionChanged(invalidateCommands);
        }
    }

    internal void InvalidateCommands()
    {
        if (IsDisposed)
        {
            return;
        }

        (_startManualControlCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceOnCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceOffCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearForceCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearAllForcesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceRowOnCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceRowOffCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearRowForceCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    public bool IsOperationPending
    {
        get => _isOperationPending;
        private set
        {
            if (!IsDisposed && SetProperty(ref _isOperationPending, value))
            {
                NotifySelectionChanged();
            }
        }
    }

    public ICommand StartManualControlCommand => _startManualControlCommand ??=
        new AsyncRelayCommand(
            _ => DispatchAsync(new StartManualControlCommand()),
            _ => CanStartManualControl());

    public ICommand ForceOnCommand => _forceOnCommand ??= new AsyncRelayCommand(
        _ => SetForceAsync(true),
        _ => CanForceOn);

    public ICommand ForceOffCommand => _forceOffCommand ??= new AsyncRelayCommand(
        _ => SetForceAsync(false),
        _ => CanForceOff);

    public ICommand ClearForceCommand => _clearForceCommand ??= new AsyncRelayCommand(
        _ => SetForceAsync(null),
        _ => CanClearForce);

    public ICommand ClearAllForcesCommand => _clearAllForcesCommand ??= new AsyncRelayCommand(
        _ => ClearAllForcesAsync(),
        _ => CanClearAllForces);

    // A4 #135: 표의 행 단위 강제. CommandParameter로 행(DigitalIoSignalItemViewModel)을 받는다.
    public ICommand ForceRowOnCommand => _forceRowOnCommand ??= new AsyncRelayCommand(
        row => SetForceAsync(row as DigitalIoSignalItemViewModel, true),
        CanForceRow);

    public ICommand ForceRowOffCommand => _forceRowOffCommand ??= new AsyncRelayCommand(
        row => SetForceAsync(row as DigitalIoSignalItemViewModel, false),
        CanForceRow);

    public ICommand ClearRowForceCommand => _clearRowForceCommand ??= new AsyncRelayCommand(
        row => SetForceAsync(row as DigitalIoSignalItemViewModel, null),
        CanForceRow);

    private bool CanForceRow(object? parameter) => !IsDisposed
        && IsEnabled
        && !IsOperationPending
        && parameter is DigitalIoSignalItemViewModel { IsInput: true, IsFaulted: false };

    // 디스패처가 없으면 스냅샷 적용이 실행 루프 스레드와 호출 스레드에서 겹칠 수 있어 Signals 변경을 직렬화한다.
    private readonly object _applySnapshotGate = new();

    public void ApplySnapshot(SimulationSnapshot snapshot)
    {
        lock (_applySnapshotGate)
        {
            ApplySnapshotCore(snapshot);
        }
    }

    private void ApplySnapshotCore(SimulationSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (IsDisposed)
        {
            return;
        }

        string? selectedId = SelectedSignal?.Id;
        var orderedSignals = snapshot.Signals
            .OrderBy(signal => signal.Id, StringComparer.Ordinal)
            .ToArray();
        bool sameConfiguration = orderedSignals.Length == Signals.Count
            && orderedSignals.Select(signal => (signal.Id, signal.Name, signal.Kind))
                .SequenceEqual(Signals.Select(signal => (signal.Id, signal.Name, signal.Kind)));
        Dictionary<string, LiveIoTag>? liveIoTags = null;
        Dictionary<string, string>? liveIoNames = null;
        if (ProjectLookup is { } getProject) (liveIoTags, liveIoNames) = GetLiveIoTags(getProject());
        void ApplyLiveIoTag(DigitalIoSignalItemViewModel row, int index)
        {
            LiveIoTag? tag = liveIoTags is not null && liveIoTags.TryGetValue(row.Id, out var match) ? match : null;
            row.ApplyLiveIoTag(tag, (liveIoTags?.Count ?? 0) + index, liveIoNames?.GetValueOrDefault(row.Id));
        }
        if (!sameConfiguration)
        {
            Signals.Clear();
            for (var index = 0; index < orderedSignals.Length; index++)
            {
                var signal = orderedSignals[index];
                var row = new DigitalIoSignalItemViewModel(signal.Id, signal.Name, signal.Kind);
                ApplyLiveIoTag(row, index);
                Signals.Add(row);
            }
        }
        else
        {
            // 신호 구성이 같아도 레시피의 장치 이름, 부품 순서, 보드 번호는 바뀔 수 있다.
            for (var index = 0; index < orderedSignals.Length; index++)
            {
                ApplyLiveIoTag(Signals[index], index);
            }
        }

        if (!sameConfiguration)
        {
            // 신호 구성이 바뀌면 새 구성에 없는 id의 보관값을 지운다.
            var ids = orderedSignals.Select(signal => signal.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var staleId in _sessionForces.Keys.Where(id => !ids.Contains(id)).ToArray())
            {
                _sessionForces.Remove(staleId);
            }
        }

        // 필드 갱신이 루프 뒤라 새 스냅샷 값으로 실행 중 여부를 먼저 판정한다.
        bool live = IsLiveState(
            snapshot.RunMode,
            snapshot.ControlOwner,
            snapshot.AutomaticRun.IsActive,
            snapshot.Sequences.Any(sequence =>
                sequence.Status == OpenVisionLab.Machine.Sequence.Runtime.SequenceExecutionStatus.Running));
        var recoveryInputs = RecoveryInputs(snapshot);
        var faultedInputs = MachineModules.Current.Get<IConditionsShellModule>()?.GetFaultedDigitalInputs(snapshot);
        for (var index = 0; index < orderedSignals.Length; index++)
        {
            var signal = orderedSignals[index];
            bool? effective = live || signal.Kind == ChannelKind.DigitalInput && recoveryInputs.Contains(signal.Id, StringComparer.Ordinal)
                ? signal.OverrideValue
                : _sessionForces.TryGetValue(signal.Id, out var held) ? held : null;
            Signals[index].Apply(signal, faultedInputs?.Contains(signal.Id) == true, effective);
        }

        SelectedSignal = Signals.FirstOrDefault(signal =>
                string.Equals(signal.Id, selectedId, StringComparison.Ordinal))
            ?? Signals.FirstOrDefault(signal => signal.IsInput)
            ?? Signals.FirstOrDefault();
        if (_projectId != snapshot.ProjectId || _runtimeGeneration != snapshot.RuntimeGeneration
            || _controlOwner != snapshot.ControlOwner || IsLive != live || !ReferenceEquals(_recoverySignalIds, recoveryInputs))
            _forceEditVersion++;
        _projectId = snapshot.ProjectId;
        _runtimeGeneration = snapshot.RuntimeGeneration;
        _runMode = snapshot.RunMode;
        _controlOwner = snapshot.ControlOwner;
        _signalRevision = snapshot.SignalRevision;
        _automaticRunActive = snapshot.AutomaticRun.IsActive;
        _sequenceRunActive = snapshot.Sequences.Any(sequence =>
            sequence.Status == OpenVisionLab.Machine.Sequence.Runtime.SequenceExecutionStatus.Running);
        _recoverySignalIds = recoveryInputs;

        OnPropertyChanged(nameof(HasSignals));
        OnPropertyChanged(nameof(ControlOwnerText));
        OnPropertyChanged(nameof(SignalRevisionText));
        NotifyForcedCountChanged();
        NotifySelectionChanged();
    }

    public void RefreshLocalization()
    {
        if (IsDisposed)
        {
            return;
        }

        foreach (var signal in Signals)
        {
            signal.RefreshLocalization();
        }
        OnPropertyChanged(nameof(ControlOwnerText));
        OnPropertyChanged(nameof(ForcedCountText));
        NotifySelectionChanged();
    }

    private void NotifyForcedCountChanged()
    {
        OnPropertyChanged(nameof(ForcedCount));
        OnPropertyChanged(nameof(ForcedCountText));
        OnPropertyChanged(nameof(HasForced));
        OnPropertyChanged(nameof(CanClearAllForces));
    }

    private bool CanStartManualControl() => !IsDisposed
        && IsEnabled
        && !IsOperationPending
        && _runMode == SimulationRunMode.Paused
        && _controlOwner != SimulationControlOwner.Manual
        && !_automaticRunActive
        && !_sequenceRunActive;

    private bool CanForceSelected() => !IsDisposed
        && IsEnabled
        && !IsOperationPending
        && SelectedSignal?.IsInput == true
        && !SelectedSignal.IsFaulted;

    // 일시정지라도 자동 실행이 진행 중이면 실행 중으로 본다. 실행 없는 일시정지는 대기다.
    private static bool IsLiveState(
        SimulationRunMode runMode,
        SimulationControlOwner owner,
        bool automaticRunActive,
        bool sequenceRunActive) => automaticRunActive
        || sequenceRunActive
        || owner == SimulationControlOwner.Manual
        || runMode is SimulationRunMode.RealTime
            or SimulationRunMode.FastForward
            or SimulationRunMode.SingleStep
            or SimulationRunMode.SequenceStep;

    private bool IsLive => IsLiveState(_runMode, _controlOwner, _automaticRunActive, _sequenceRunActive);

    private IReadOnlyList<string> RecoveryInputs(SimulationSnapshot snapshot)
    {
        if (snapshot.Recovery is null || snapshot.RunMode != SimulationRunMode.Paused
            || snapshot.ControlOwner != SimulationControlOwner.EmbeddedSequence || snapshot.AutomaticRun.IsActive
            || MachineModules.Current.Get<IConditionsShellModule>()?.HasFaults(snapshot) == true || snapshot.Axes.Any(axis => axis.DriveAlarmActive)
            || string.IsNullOrEmpty(snapshot.ProjectId) || snapshot.RuntimeGeneration <= 0
            || ProjectLookup?.Invoke().Id != snapshot.ProjectId) return Array.Empty<string>();
        bool interrupted = false;
        foreach (var sequence in snapshot.Sequences)
        {
            if (sequence.Status == SequenceExecutionStatus.Running) return Array.Empty<string>();
            if (sequence.Status != SequenceExecutionStatus.Faulted) continue;
            if (sequence.LastError?.Code != SequenceExecutionErrorCode.FeatureInterrupted) return Array.Empty<string>();
            interrupted = true;
        }
        return interrupted ? snapshot.Recovery.RecoverySignalIds : Array.Empty<string>();
    }

    private bool IsRecoveryInput(string id) => _recoverySignalIds.Contains(id, StringComparer.Ordinal)
        && ProjectLookup?.Invoke().Id == _projectId;

    // 실행 중이 아닐 때 건 강제값은 엔진에 보내지 않고 세션 값으로 보관한다(다음 자동 실행 시작 때 적용).
    private readonly Dictionary<string, bool> _sessionForces = new(StringComparer.Ordinal);

    private Task SetForceAsync(bool? forcedValue) => SetForceAsync(SelectedSignal, forcedValue);

    // 알람 띠의 [트리거 입력 보내기]용: 입력 신호 channelId를 세션 강제 ON으로 둔다(대기 중이면 보관, 실행 중이면 엔진에 보냄). 보내기는 기다리지 않는다.
    public bool ForceInputOn(string channelId)
    {
        if (IsDisposed)
        {
            return false;
        }

        DigitalIoSignalItemViewModel? row;
        lock (_applySnapshotGate)
        {
            row = Signals.FirstOrDefault(signal => signal.IsInput && !signal.IsFaulted
                && string.Equals(signal.Id, channelId, StringComparison.Ordinal));
        }

        if (row is null)
        {
            return false;
        }

        _ = SetForceAsync(row, true).ContinueWith(
            task => System.Diagnostics.Trace.TraceError(task.Exception!.ToString()),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        return true;
    }

    private Task SetForceAsync(DigitalIoSignalItemViewModel? selected, bool? forcedValue)
    {
        if (selected is null || IsDisposed)
        {
            return Task.CompletedTask;
        }

        lock (_applySnapshotGate)
        {
            _forceEditVersion++;
            if (forcedValue is { } value)
            {
                _sessionForces[selected.Id] = value;
            }
            else
            {
                _sessionForces.Remove(selected.Id);
            }
        }

        bool recovery = selected.IsInput && IsRecoveryInput(selected.Id);
        if (forcedValue is null || IsLive || recovery)
        {
            return DispatchAsync(new SetVirtualInputForceCommand(selected.Id, forcedValue)
            {
                ExpectedRuntime = recovery ? new SimulationRuntimeIdentity(_projectId, _runtimeGeneration) : null
            });
        }

        selected.SetOverride(forcedValue);
        NotifyForcedCountChanged();
        NotifySelectionChanged();
        return Task.CompletedTask;
    }

    public async Task<int> ApplySessionForcesAsync(CancellationToken cancellationToken = default)
    {
        KeyValuePair<string, bool>[] held;
        HashSet<string> sendable;
        lock (_applySnapshotGate)
        {
            held = _sessionForces.ToArray();
            sendable = Signals
                .Where(signal => signal.IsInput && !signal.IsFaulted)
                .Select(signal => signal.Id)
                .ToHashSet(StringComparer.Ordinal);
        }

        var accepted = 0;
        foreach (var (id, value) in held)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed)
            {
                break;
            }

            if (sendable.Contains(id)
                && (await _dispatch(new SetVirtualInputForceCommand(id, value))).IsAccepted)
            {
                accepted++;
            }
        }

        return accepted;
    }

    // 새 레시피를 열 때 보관값만 비운다. 엔진 런타임은 이미 재구성되어 오버라이드가 없으므로 명령은 보내지 않는다.
    public void ClearSessionForces()
    {
        if (IsDisposed)
        {
            return;
        }

        lock (_applySnapshotGate)
        {
            _sessionForces.Clear();
            _forceEditVersion++;
        }

        if (!IsLive)
        {
            // 대기 중 표시되는 값은 보관값뿐이므로 표에서 바로 지운다.
            foreach (var row in Signals.Where(signal => signal.OverrideValue.HasValue && !IsRecoveryInput(signal.Id)))
            {
                row.SetOverride(null);
            }
        }

        NotifyForcedCountChanged();
        NotifySelectionChanged();
    }

    private async Task ClearAllForcesAsync()
    {
        long version;
        List<(DigitalIoSignalItemViewModel Signal, bool Value)> cleared = [];
        var live = IsLive;
        var targets = Signals.Where(signal => signal.CanForce && signal.OverrideValue.HasValue)
            .Select(signal => (Signal: signal, Value: signal.OverrideValue!.Value)).ToArray();
        lock (_applySnapshotGate)
        {
            _sessionForces.Clear();
            version = ++_forceEditVersion;
        }

        if (!live)
        {
            // 대기 중에는 다음 스냅샷을 기다리지 않고 표에서 바로 푼다.
            foreach (var target in targets.Where(target => !IsRecoveryInput(target.Signal.Id))) target.Signal.SetOverride(null);
        }

        NotifyForcedCountChanged();
        NotifySelectionChanged();
        foreach (var target in targets)
        {
            if (IsDisposed || version != _forceEditVersion) return;

            bool recovery = IsRecoveryInput(target.Signal.Id);
            if (await DispatchAsync(new SetVirtualInputForceCommand(target.Signal.Id, null)
                { ExpectedRuntime = recovery ? new SimulationRuntimeIdentity(_projectId, _runtimeGeneration) : null }) || !live && !recovery)
                cleared.Add(target);
        }
        if (cleared.Count == 0 || IsDisposed || version != _forceEditVersion) return;
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Io.ClearedForceUndo"), cleared.Count);
        ForceToastActionNotifier?.Invoke(text, OpenVisionLanguageService.T("R24.Revert"),
            () => _ = RestoreClearedForcesAsync(version, cleared));
    }

    private async Task RestoreClearedForcesAsync(long version, IReadOnlyList<(DigitalIoSignalItemViewModel Signal, bool Value)> cleared)
    {
        bool IsCurrent() => !IsDisposed && IsEnabled && !IsOperationPending && version == _forceEditVersion;
        bool IsAvailable(DigitalIoSignalItemViewModel signal) => Signals.Contains(signal) && signal.CanForce && signal.OverrideValue is null;
        if (!IsCurrent() || cleared.Any(target => !IsAvailable(target.Signal))) return;

        foreach (var (signal, value) in cleared)
        {
            if (!IsCurrent() || !IsAvailable(signal)) return;
            await SetForceAsync(signal, value);
            version++;
        }
    }

    private async Task<bool> DispatchAsync(SimulationCommand command)
    {
        if (IsDisposed)
        {
            return false;
        }

        IsOperationPending = true;
        try
        {
            if (!IsDisposed)
            {
                SimulationCommandResult result = await _dispatch(command);
                if (!IsDisposed && command is SetVirtualInputForceCommand)
                {
                    // 엔진은 코드로 거부 이유를 내고 문구는 여기서 TSV 키로 번역한다(spec5 7.12).
                    _forceRejectionKey = !result.IsAccepted && result.ErrorCode == SimulationCommandErrorCode.ForceTagReadOnly
                        ? "Io.ForceTagReadOnly"
                        : null;
                    OnPropertyChanged(nameof(OperationHintText));
                }
                return result.IsAccepted;
            }
            return false;
        }
        finally
        {
            if (IsDisposed)
            {
                _isOperationPending = false;
            }
            else
            {
                IsOperationPending = false;
            }
        }
    }

    private string? _forceRejectionKey;

    private string GetOperationHintText()
    {
        if (_forceRejectionKey is not null)
        {
            return OpenVisionLanguageService.T(_forceRejectionKey);
        }
        if (!HasSignals)
        {
            return OpenVisionLanguageService.T("Io.NoSignalsHint");
        }
        if (SelectedSignal is null)
        {
            return OpenVisionLanguageService.T("Io.SelectSignalHint");
        }
        if (!SelectedSignal.IsInput)
        {
            return OpenVisionLanguageService.T("Io.ForceTagReadOnly") + " "
                + OpenVisionLanguageService.T("Io.OutputReadOnlyHint");
        }
        if (SelectedSignal.IsFaulted)
        {
            return OpenVisionLanguageService.T("Io.FaultInterlockHint");
        }
        if (SelectedSignal.OverrideValue.HasValue)
        {
            return OpenVisionLanguageService.T("Io.ForcedHint");
        }
        return OpenVisionLanguageService.T(IsLive || SelectedSignal is { } selected && IsRecoveryInput(selected.Id) ? "Io.LiveForceHint" : "Io.IdleForceHint");
    }

    private void NotifySelectionChanged(bool invalidateCommands = true)
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(HasSelectedSignal));
        OnPropertyChanged(nameof(IsSelectedInput));
        OnPropertyChanged(nameof(IsSelectedFaulted));
        OnPropertyChanged(nameof(SelectedValueText));
        OnPropertyChanged(nameof(SelectedNominalValueText));
        OnPropertyChanged(nameof(SelectedForceText));
        OnPropertyChanged(nameof(OperationHintText));
        OnPropertyChanged(nameof(CanForceOn));
        OnPropertyChanged(nameof(CanForceOff));
        OnPropertyChanged(nameof(CanClearForce));
        if (invalidateCommands)
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        (_startManualControlCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceOnCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceOffCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearForceCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearAllForcesCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceRowOnCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_forceRowOffCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (_clearRowForceCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
}
