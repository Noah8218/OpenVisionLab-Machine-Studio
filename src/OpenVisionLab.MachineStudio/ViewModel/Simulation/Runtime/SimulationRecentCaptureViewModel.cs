using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Reads the current simulation run for the scene's recent capture card and owns only that card's camera choice.</summary>
public sealed class SimulationRecentCaptureViewModel : ViewModelBase
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private MainViewModel? _main;
    private ActiveRunCaptureSnapshot? _signaledSnapshot;
    private int _updateQueued;
    private MachineProjectDocument? _document;
    private string? _pinnedCamera;
    private string? _activeRunId;
    private ActiveRunCaptureSnapshot? _activeSnapshot;
    private MachineRunRecord? _archived;
    private IReadOnlyList<RunCaptureRecord> _captures = [];
    private IReadOnlyList<CameraChoice> _choices = [];
    private RunCaptureRecord? _displayedRecord;
    private RunCaptureDisplay? _displayed;

    internal SimulationRecentCaptureViewModel()
    {
        ChooseCameraCommand = new RelayCommand(ChooseCamera);
        OpenResultCommand = new RelayCommand(_ => OpenResultFromCard(), _ => CanOpenResult, useCommandManagerRequery: false);
    }

    internal Func<Action?>? PrepareResultView { get; set; }
    public RelayCommand ChooseCameraCommand { get; }
    public RelayCommand OpenResultCommand { get; }
    public int CaptureCount => _captures.Count;
    public IReadOnlyList<CameraChoice> Choices => _choices;
    public bool HasCameraChoices => _choices.Count > 1;
    public RunCaptureDisplay? Displayed => _displayed;
    public bool CanOpenResult => _archived is not null && _displayedRecord is not null;
    public string VerdictText => Displayed?.Record is { VerdictSource: "builtIn" or "external" or "forced", Verdict: "OK" or "NG" } record
        ? record.Verdict! : OpenVisionLanguageService.T("Camera.FrameNoVerdict");

    public string Caption
    {
        get
        {
            if (Displayed is not { } display) return string.Empty;
            var frame = display.Record;
            var missing = OpenVisionLanguageService.T("RunHistory.Missing");
            // 촬영 · 제품 ID와 내용 SHA-256은 화면 글에서 뺀다(사용자 지시 2026-12-03). 제품은 기록 밖 화면이라 실행 번호 없이 "WP001" 꼴로 보인다.
            var product = frame.ProductId is null ? missing
                : ScreenNames.Product(new MachineRunRecord(), frame.ProductId, null);
            return $"{display.CameraLabel}\n{ScreenNames.Capture(frame.AcquisitionId)} · {product}\n{frame.PixelFormat ?? missing} · " +
                $"{frame.Width?.ToString(CultureInfo.CurrentCulture) ?? missing}×{frame.Height?.ToString(CultureInfo.CurrentCulture) ?? missing}" +
                (string.IsNullOrWhiteSpace(frame.ImageError) ? string.Empty : $"\n{frame.ImageError}");
        }
    }

    internal void Attach(MainViewModel? main)
    {
        if (ReferenceEquals(_main, main)) return;
        if (_main is not null)
        {
            _main.PropertyChanged -= OnMainChanged;
            _main.SceneSnapshots.SnapshotPublished -= OnSnapshotPublished;
            OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
        }
        _main = main;
        if (_main is not null)
        {
            _main.PropertyChanged += OnMainChanged;
            _main.SceneSnapshots.SnapshotPublished += OnSnapshotPublished;
            OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
            Refresh();
        }
    }

    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(MainViewModel.SimulationSummaryCountsText) or nameof(MainViewModel.HasActiveSimulationRun))
            Refresh();
    }

    private void OnSnapshotPublished(object? sender, EventArgs e)
    {
        var main = _main;
        if (main is null || !ReferenceEquals(sender, main.SceneSnapshots)) return;
        var snapshot = main.ReadSimulationActiveCaptures();
        if (ReferenceEquals(Interlocked.Exchange(ref _signaledSnapshot, snapshot), snapshot)
            || Interlocked.Exchange(ref _updateQueued, 1) != 0) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Interlocked.Exchange(ref _updateQueued, 0);
            Refresh();
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(VerdictText));
        OnPropertyChanged(nameof(Caption));
    }

    internal void Refresh()
    {
        if (_main is not { } main) return;
        var document = main.CurrentProject;
        if (!ReferenceEquals(_document, document))
        {
            _document = document;
            _pinnedCamera = _activeRunId = null;
            _activeSnapshot = null;
            _archived = null;
            SetSource([]);
        }

        if (main.ActiveRunId is { } activeId)
        {
            var snapshot = main.ReadSimulationActiveCaptures();
            if (snapshot is null || snapshot.ProjectId != document.Id || snapshot.RunId != activeId) snapshot = null;
            if (_activeRunId == activeId && ReferenceEquals(_activeSnapshot, snapshot)) return;
            _activeRunId = activeId;
            _activeSnapshot = snapshot;
            _archived = null;
            SetSource(snapshot?.Captures.Select(capture => capture.Metadata).ToArray() ?? []);
            return;
        }

        var latest = main.RunHistory.LatestSessionRunId;
        // The active ID disappears before archiving. Keep its own capture during that handoff.
        if (_activeRunId is not null && _activeRunId != latest) return;
        var archived = latest is null ? null : main.RunHistory.Runs.FirstOrDefault(entry => entry.Record.Id == latest
            && entry.Record.RecipeId == document.Id
            && string.Equals(entry.Record.ProjectPath, main.CurrentProjectPath, StringComparison.OrdinalIgnoreCase))?.Record;
        if (ReferenceEquals(_archived, archived) && _activeRunId is null) return;
        _activeRunId = null;
        _activeSnapshot = null;
        _archived = archived;
        SetSource(archived?.Captures ?? []);
    }

    private void SetSource(IReadOnlyList<RunCaptureRecord> captures)
    {
        _captures = captures;
        var latest = captures.GroupBy(record => record.CameraId, StringComparer.Ordinal).Select(group => group.Last()).ToArray();
        bool choicesChanged = !_choices.Select(choice => choice.Record.CameraId).SequenceEqual(latest.Select(record => record.CameraId), StringComparer.Ordinal);
        if (choicesChanged)
        {
            var tags = _document is { } document ? DeviceDisplayTag.ForDevices(document) : null;
            _choices = latest.Select(record =>
            {
                var name = CameraLabel(record.CameraId);
                var tag = tags?.GetValueOrDefault(record.CameraId);
                return new CameraChoice(record, string.IsNullOrEmpty(tag) || tag == name ? name : $"{tag} · {name}");
            }).ToArray();
        }
        else
            for (int index = 0; index < latest.Length; index++) _choices[index].Record = latest[index];
        UpdateDisplayed();
        OnPropertyChanged(nameof(CaptureCount));
        if (choicesChanged)
        {
            OnPropertyChanged(nameof(Choices));
            OnPropertyChanged(nameof(HasCameraChoices));
        }
    }

    // 장비 배치에서 바꾼 부품 이름(묶인 부품이 하나일 때)을 쓰고, 이름이 없거나 레시피에 없는 카메라도 장치 ID 대신 화면 글로 보인다.
    private string CameraLabel(string id) => ScreenNames.DeviceName(_document, id);

    private void ChooseCamera(object? parameter)
    {
        if (parameter is not CameraChoice choice || !_choices.Contains(choice)) return;
        _pinnedCamera = _pinnedCamera == choice.Record.CameraId ? null : choice.Record.CameraId;
        UpdateDisplayed();
    }

    private void UpdateDisplayed()
    {
        var chosen = _choices.FirstOrDefault(choice => choice.Record.CameraId == _pinnedCamera)?.Record
            ?? _captures.LastOrDefault();
        if (!ReferenceEquals(_displayedRecord, chosen))
        {
            _displayedRecord = chosen;
            if (chosen is null) _displayed = null;
            else
            {
                var source = _activeSnapshot?.Captures.FirstOrDefault(capture => ReferenceEquals(capture.Metadata, chosen))?.ToRecord() ?? chosen;
                _displayed = RunCaptureDisplay.Create(source) with { CameraName = CameraLabel(chosen.CameraId) };
            }
        }
        foreach (var choice in _choices) choice.IsDisplayed = ReferenceEquals(choice.Record, chosen);
        OnPropertyChanged(nameof(Displayed));
        OnPropertyChanged(nameof(CanOpenResult));
        OpenResultCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(VerdictText));
    }

    private void OpenResultFromCard()
    {
        var showResult = PrepareResultView?.Invoke();
        if (showResult is not null && OpenResult()) showResult();
    }

    internal bool OpenResult()
    {
        if (_main is not { } main || _archived is not { } archive || _displayedRecord is not { } frame
            || main.ActiveRunId is not null || !ReferenceEquals(_document, main.CurrentProject)
            || archive.Id != main.RunHistory.LatestSessionRunId
            || main.RunHistory.Runs.FirstOrDefault(entry => ReferenceEquals(entry.Record, archive)) is not { } run
            || !main.Navigation.OpenResultsWorkspaceCommand.CanExecute(null)) return false;
        main.Navigation.OpenResultsWorkspaceCommand.Execute(null);
        if (!main.Navigation.IsResultsWorkspace) return false;
        main.RunHistory.Selected = run;
        main.RunHistory.SelectedCapture = frame;
        return true;
    }

    public sealed class CameraChoice : ViewModelBase
    {
        private bool _isDisplayed;
        internal CameraChoice(RunCaptureRecord record, string label) { Record = record; Label = label; }
        public RunCaptureRecord Record { get; internal set; }
        public string Label { get; }
        public string DiagnosticName => string.IsNullOrEmpty(Record.CameraId) || Label == Record.CameraId
            ? Label : $"{Label} · {Record.CameraId}";
        public bool IsDisplayed { get => _isDisplayed; internal set => SetProperty(ref _isDisplayed, value); }
    }
}
