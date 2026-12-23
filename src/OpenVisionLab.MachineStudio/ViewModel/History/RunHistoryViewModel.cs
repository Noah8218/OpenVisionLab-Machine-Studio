using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Persistence.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <remarks>비교 · 재실행 · 보관 장면은 기록 모듈이 파생 형식으로 더한다. internal virtual 멤버가 그 자리이고, 이 형식만 쓰면 아무 일도 하지 않는다.</remarks>
/// <summary>Owns recipe-scoped history selection, archive retries and the last run recorded in this session (simulation summary texts).</summary>
public partial class RunHistoryViewModel : ViewModelBase, IDisposable
{
    internal readonly IRunRecordStore _store;
    internal readonly Func<MachineProjectDocument> _project;
    internal readonly Func<bool> _canApply;
    internal readonly Action<RunCaptureRecord> _openCameraSettings;
    internal readonly Predicate<RunCaptureRecord> _canOpenCameraSettings;
    internal readonly Func<MachineRunRecord, IReadOnlyList<RunInspectionRecord>> _inspections;
    internal readonly Func<Action, Task> _dispatch;
    internal readonly Action<string> _reportFailure;
    internal readonly SemaphoreSlim _storeGate = new(1, 1);
    internal readonly Dictionary<string, MachineRunRecord> _pending = new(StringComparer.Ordinal);
    internal Task _recordingTask = Task.CompletedTask;
    internal RunHistoryEntry? _selected;
    internal RunCaptureRecord? _selectedCapture;
    internal MachineProjectDocument? _appliedRecipe;
    internal string _status = string.Empty;
    internal bool _busy;
    internal bool _disposed;
    internal string _searchText = string.Empty;
    internal int _selectedEvidenceTabIndex;
    internal bool _refreshingSearch;
    internal IReadOnlyList<RunCaptureDisplay> _captureThumbnails = [];
    internal readonly List<string> _sessionRunIds = [];
    internal string? _followLatestRecipeId;

    /// <summary>보관할 실행 기록 수(설정). 0 이하이거나 null이면 지우지 않는다. 고정(pin) 개념이 없어 최신 N개만 남긴다.</summary>
    internal Func<int>? KeepCount { get; set; }
    internal string? _sessionRecipeId;

    public RunHistoryViewModel(IRunRecordStore store, Func<MachineProjectDocument> project, Func<bool> canApply, Func<Action, Task> dispatch,
        Func<MachineRunRecord, IReadOnlyList<RunInspectionRecord>>? inspections = null, Action<string>? reportFailure = null,
        Action<RunCaptureRecord>? openCameraSettings = null, Predicate<RunCaptureRecord>? canOpenCameraSettings = null)
    {
        VisibleRuns = new ListCollectionView(Runs) { Filter = item => MatchesSearch((RunHistoryEntry)item) };
        VisibleRuns.CollectionChanged += OnVisibleRunsChanged;
        _store = store;
        _project = project;
        _canApply = canApply;
        _openCameraSettings = openCameraSettings ?? (_ => { });
        _canOpenCameraSettings = canOpenCameraSettings ?? (_ => false);
        _dispatch = dispatch;
        _inspections = inspections ?? (_ => []);
        _reportFailure = reportFailure ?? (_ => { });
        ClearSearchCommand = new RelayCommand(_ => SearchText = string.Empty, _ => !IsBusy && SearchText.Length > 0);
        RefreshCommand = new AsyncRelayCommand(_ => RefreshAsync(), _ => !IsBusy, ReportError);
        RetrySaveCommand = new AsyncRelayCommand(_ => RetrySaveAsync(), _ => !IsBusy && _pending.Count > 0, ReportError);
        OpenCameraSettingsCommand = new RelayCommand(parameter =>
        {
            if (CanOpenCameraSettings(parameter)) _openCameraSettings((RunCaptureRecord)parameter!);
        }, CanOpenCameraSettings);
        Runs.CollectionChanged += OnRunsChanged;
    }

    public ObservableCollection<RunHistoryEntry> Runs { get; } = [];
    public int SelectedEvidenceTabIndex { get => _selectedEvidenceTabIndex; set => SetProperty(ref _selectedEvidenceTabIndex, value); }
    public ICollectionView VisibleRuns { get; }
    public string SearchText
    {
        get => _searchText;
        set { if (SetProperty(ref _searchText, value)) { RefreshSearch(); ClearSearchCommand.RaiseCanExecuteChanged(); } }
    }
    public bool HasNoSearchMatches => !IsEmpty && VisibleRuns.IsEmpty;
    public RunHistoryEntry? Selected
    {
        get => _selected;
        set
        {
            if (value is { IsRestored: true } || _refreshingSearch && value is null) return;
            _followLatestRecipeId = null;
            if (!SetProperty(ref _selected, value)) return;
            _traceProductIds = null;
            _traceProductId = null;
            _appliedRecipe = value?.AppliedRecipe;
            OnRunSelecting(value);
            _captureThumbnails = value is null ? [] : CreateCaptureThumbnails(value);
            SelectedCapture = value?.HeightFaultCapture ?? _captureThumbnails.FirstOrDefault()?.Record;
            OnRunSelected();
            ChangedSelection();
        }
    }

    public RunCaptureRecord? SelectedCapture
    {
        get => _selectedCapture;
        set
        {
            if (SelectedCapture == value) return;
            bool clearTrace = IsProductTraceFiltered && value is not null && value.ProductId != _traceProductId;
            if (clearTrace) (_traceProductIds, _traceProductId) = (null, null);
            if (!SetProperty(ref _selectedCapture, value)) return;
            foreach (var name in new[] { nameof(CaptureImage), nameof(CaptureDescription), nameof(HeightLegendText), nameof(HasHeightLegend),
                         nameof(CaptureDescriptionTip), nameof(CaptureImageStatusText), nameof(SelectedCaptureThumbnail), nameof(CaptureValidityMask),
                         nameof(CaptureReadingText), nameof(SelectedTraceProduct), nameof(HasSelectedTraceProduct), nameof(TraceLocationText) })
                OnPropertyChanged(name);
            if (clearTrace) NotifyProductTrace();
            OnSelectedCaptureChanged();
            InvalidateCommands();
        }
    }
    public IReadOnlyList<RunCaptureDisplay> CaptureThumbnails => _captureThumbnails;
    public RunCaptureDisplay? SelectedCaptureThumbnail
    {
        get => CaptureThumbnails.FirstOrDefault(capture => ReferenceEquals(capture.Record, SelectedCapture));
        set { if (value is not null) SelectedCapture = value.Record; }
    }
    public bool IsBusy { get => _busy; internal set { if (SetProperty(ref _busy, value)) InvalidateCommands(); } }
    public bool HasPendingSaves => _pending.Count > 0;
    public bool IsEmpty => Runs.Count == 0;
    /// <summary>보관 모듈이 없어 앱을 닫으면 기록이 사라진다.</summary>
    public bool IsSessionOnly => _store is SessionRunRecordStore;
    public string LatestRunStatusText => Runs.FirstOrDefault() is { } run
        ? string.Format(CultureInfo.CurrentCulture, T("R24.Bottom.Run"), run.Number, run.Outcome)
        : T("R24.Bottom.NoRun");
    public string StatusText { get => _status; internal set => SetProperty(ref _status, value); }
    // 이 세션에서 지금 레시피로 녹화돼 들어온 마지막 실행. 폴더에서 읽어 온 예전 기록은 포함하지 않는다. 기록은 실행이 끝난 뒤에 생기므로 실행 중에는 직전 값이 남는다.
    internal RunHistoryEntry? SessionRun => _sessionRecipeId == _project().Id && _sessionRunIds.LastOrDefault(id => Runs.Any(run => run.Record.Id == id)) is { } id ? Runs.First(run => run.Record.Id == id) : null;
    public bool HasSessionRun => SessionRun is not null;
    /// <summary>이 세션에서 마지막으로 끝난 실행의 ID.</summary>
    public string? LatestSessionRunId => SessionRun?.Record.Id;

    internal void SelectLatestSessionRun()
    {
        if (_disposed) return;
        if (SessionRun is { } run)
        {
            if (!MatchesSearch(run)) SearchText = string.Empty;
            Selected = run;
        }
        _followLatestRecipeId = _project().Id;
    }
    // 실행 번호는 화면 어디서나 하나(총괄 결정 2026-12-03): 보관 기록 순번(오래된 기록부터 1, RunHistoryEntry.Number). 진행 중인 실행은 보관 기록 수 + 1.
    // shortcut: 기록에 번호를 저장하지 않으므로 보관 수(KeepCount)를 넘어 옛 기록이 지워지면 남은 기록과 진행 중 번호가 그만큼 당겨진다. 기록에 실행 번호를 저장하게 되면 그 값으로 바꾼다.
    /// <summary>보관 기록 순번(1부터). 목록에 없는 기록이면 null.</summary>
    public int? RunNumber(string runId) => Runs.FirstOrDefault(run => run.Record.Id == runId)?.Number is > 0 and var number ? number : null;
    /// <summary>진행 중인 실행이 보관되면 받을 번호(보관 기록 수 + 1). 보관할 때 옛 기록이 지워지면 실제 번호는 그만큼 작아진다.</summary>
    public int ActiveRunNumber => Runs.Count + 1;
    public string SessionRunNumberText => SessionRun is { Number: > 0 } run ? "#" + run.Number.ToString(CultureInfo.CurrentCulture) : string.Empty;
    public string SessionRunStripText => SessionRun is not { } session ? string.Empty : string.Format(CultureInfo.CurrentCulture, T("SimView.RunNo"), session.Number);
    // 사용성 평가 2026-12-03(시안 v22): NG 샘플을 OK로 내보내도 "정상 완료 · 제품 OK 1 · NG 0"만 보여 성공처럼 읽혔다.
    // 정답이 있는 제품(또는 고정 지그 이미지)과 판정이 다르면 끝에 "미검 n" · "과검 n"을 붙인다. 계산은 결과 창 정답 대조와 같다.
    public string SessionRunProductText => SessionRun?.Record is { } record
        ? RunResultHeadline.VerdictLine(record, new RunOutcomePresentation(record, ProcessGoalDisplay.RecordedRecipe(record)))
        + TruthMismatchText(record) : string.Empty;
    /// <summary>이 세션 마지막 실행에 미검 또는 과검이 있으면 참. 실행 요약 · 실행 줄의 결과 글자를 경고색으로 바꾼다.</summary>
    public bool HasSessionRunTruthMismatch => SessionRun?.Record is { } record && TruthMismatchText(record).Length > 0;
    internal static string TruthMismatchText(MachineRunRecord record)
    {
        var (_, _, overkill, miss) = RunResultSummaryViewModel.CompareTruth(record);
        return (miss > 0 ? " · " + string.Format(CultureInfo.CurrentCulture, T("SimView.TruthMiss"), miss) : string.Empty)
            + (overkill > 0 ? " · " + string.Format(CultureInfo.CurrentCulture, T("SimView.TruthOverkill"), overkill) : string.Empty);
    }
    public int SessionRunCount => _sessionRecipeId == _project().Id ? _sessionRunIds.Count : 0;
    public string SessionRunOutcomeText => SessionRun?.Outcome ?? string.Empty;
    internal bool _runActive;
    // 실행 중에는 아직 끝나지 않은 실행이라 알람 정지로 세지 않는다. MainViewModel.IsRunning이 알려 준다.
    public void SetRunActive(bool active) { if (_runActive == active) return; _runActive = active; NotifySessionRun(); }
    // 시안 r94List: 알람 수는 가장 최근 실행이 알람 정지(Faulted)로 끝났을 때만 1, 지난 실행의 알람 정지는 수에서 빼고 안내 한 줄로 남긴다.
    public int LatestAlarmStopCount => !_runActive && SessionRun?.Record.Outcome == "Faulted" ? 1 : 0;
    public bool HasLatestAlarmStop => LatestAlarmStopCount > 0;
    public int PastAlarmStopCount => _sessionRecipeId == _project().Id
        ? Math.Max(0, _sessionRunIds.Count(id => Runs.FirstOrDefault(run => run.Record.Id == id)?.Record.Outcome == "Faulted") - LatestAlarmStopCount) : 0;
    public string LatestAlarmStopText => LatestAlarmStopCount > 0 && SessionRun is { } run
        ? SessionRunNumberText + " · " + (run.HeightFaultText ?? run.Record.Faults.FirstOrDefault() ?? T("RunHistory.Faulted")) : string.Empty;
    public string PastAlarmStopNoteText => PastAlarmStopCount == 0 ? string.Empty : string.Format(CultureInfo.CurrentCulture, T("SimView.PastAlarmStops"), PastAlarmStopCount);
    public bool HasPastAlarmStopNote => PastAlarmStopNoteText.Length > 0;
    public string SessionRunCountsText => SessionRun?.Record is { } record ? string.Format(CultureInfo.CurrentCulture, T("SimView.CaptureInspectionCount"), record.Captures.Count, record.Inspections.Count) : string.Empty;
    // R5G1: 앱 막대 실행 상태 글자. 정상 완료이고 목표 미달이면 미달 문구, 아니면 SessionRunOutcomeText 그대로.
    public string SessionRunStateText => SessionRun?.Record is { Outcome: "Completed" } record && ProcessGoalDisplay.Build(record) is { HasFail: true } goal ? goal.StateText : SessionRunOutcomeText;
    public bool HasProducts => Products.Count > 0;
    public string CaptureImageStatusText => SelectedCapture is null ? T("RunHistory.NoCaptures")
        : SelectedCapture.Pixels is null ? T("RunHistory.ImageMissing")
        : CaptureImage is null ? T("RunHistory.ImageUnreadable") : string.Empty;
    public string CaptureDescription => DescribeCapture(SelectedCapture);
    /// <summary>
    /// 높이 색 범례. 오른쪽 실행 결과 칸을 요약만 보이게 바꾸며 빠진 것을 가운데 [촬영 이미지] 탭 이미지 바로 아래로 옮겼다(사용자 결정 2026-12-06).
    /// 고른 촬영이 높이맵(3D)일 때만 글이 있고, 범위도 그 촬영의 값이다. 2D 촬영을 고르거나 고른 촬영이 없으면 빈 글이며 범례가 숨는다.
    /// </summary>
    public string HeightLegendText => HasHeightLegend ? RunResultSummaryViewModel.HeightLegend([SelectedCapture!]) ?? string.Empty : string.Empty;
    public bool HasHeightLegend => SelectedCapture is { PixelFormat: "HeightMapFloat32LE", RawRaster: null };
    public ImageSource? CaptureImage => SelectedCaptureThumbnail?.Image;
    public ImageSource? CaptureValidityMask
    {
        get
        {
            if (SelectedCapture is not { PixelFormat: "HeightMapFloat32LE", Width: > 0 and var width,
                    Height: > 0 and var height, RawRaster: { ValidityMask: { } mask } raster }
                || (long)width * height != mask.LongLength || !raster.MatchesValidityMask(mask.Length))
                return null;
            byte[] pixels = Array.ConvertAll(mask, value => value == 1 ? (byte)255 : (byte)0);
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, pixels, width);
            image.Freeze();
            return image;
        }
    }
    // 제품 번호 · 카메라 칸은 ScreenNames 규칙(R〈실행 번호〉-WP〈순번〉 · FIX-〈유닛〉, 카메라 "이름 · 태그"). 원래 제품 키는 행 도움말(ProductIdTip)에만 둔다.
    public IReadOnlyList<RunProductDisplay> Products
    {
        get
        {
            if (Selected is not { } entry) return [];
            var recipe = RecipeOf(entry);
            var devices = DevicesOf(entry);
            var tacts = RunResultHeadline.ProductTacts(entry.Record);
            return entry.Record.Products.Select(product =>
            {
                var captures = entry.Record.Captures.Where(capture => capture.ProductId == product.Id).ToArray();
                // 푸셔 이름: 기록의 적용 레시피 문서가 있으면 그 배치 이름 규칙(ScreenNames.DeviceName(문서, id)), 없으면 장치 목록 이름.
                var pusher = product.PusherId is null ? null
                    : entry.AppliedRecipe is { } applied ? ScreenNames.DeviceName(applied, product.PusherId)
                    : ScreenNames.DeviceName(devices.Count > 0 ? devices : _project().Devices, product.PusherId);
                // 이 제품을 찍던 2D 촬영 스텝에서 알람으로 멈췄으면 [2D 검사] 칸이 촬영 실패를 보인다. 그 카메라는 촬영 기록이 없을 수 있어 태그 목록에 더한다.
                var failedCamera = RunResultHeadline.FailedTwoDCaptureCamera(entry.Record, recipe, product);
                var cameraIds = captures.Select(capture => capture.CameraId).Append(failedCamera).OfType<string>().Distinct().ToArray();
                return new RunProductDisplay(product, captures, pusher)
                {
                    ProductNumber = ScreenNames.Product(entry.Record, product.Id, entry.Number, recipe),
                    CameraNames = cameraIds.ToDictionary(id => id, id => RecordCameraName(entry, id)),
                    CameraTags = cameraIds.ToDictionary(id => id, id => RunResultHeadline.CameraTag(devices, id)),
                    FailedCaptureCameraId = failedCamera,
                    IsInspectionNotApplicable = OutcomeSummary?.IsInspectionNotApplicable == true,
                    IsArchivedOkWithoutEvidence = OutcomeSummary?.HasArchivedOkWithoutEvidence == true,
                    Tact = tacts.GetValueOrDefault(product.Id) ?? new("—"),
                    TruthCell = RunResultHeadline.TruthCell(RunResultSummaryViewModel.Truth(entry.Record, product), product.Verdict),
                    UnitText =string.IsNullOrEmpty(product.UnitId) ? null : ScreenNames.UnitOrSequence(recipe, product.UnitId, null),
                    MaterialTraceText = MaterialTrace(entry.Record, product, recipe),
                };
            }).ToArray();
        }
    }

    internal static string MaterialTrace(MachineRunRecord run, RunProductRecord product, MachineProjectDocument? recipe)
    {
        static string T(string key) => OpenVisionLanguageService.T(key);
        string Position(string? id) => recipe?.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(component => component.Id == id)?.Name ?? T("RunHistory.Missing");
        var lines = new List<string>();
        if (product.SourceRow is { } row && product.SourceColumn is { } column)
            lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Material.SourceCell"), Position(product.SourcePositionId), row, column, product.SourceSlot));
        else if (product.SourceSlot is { } slot)
            lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Material.SourceSlot"), Position(product.SourcePositionId), slot));
        if (product.DestinationRow is { } destinationRow && product.DestinationColumn is { } destinationColumn)
            lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Material.DestinationCell"), Position(product.ExitPositionId), destinationRow, destinationColumn));
        foreach (var handoff in run.MaterialHandoffs?.Where(item => item.ProductId == product.Id) ?? [])
            lines.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Material.Handoff"), handoff.Seconds.ToString("0.###", CultureInfo.CurrentCulture),
                ScreenNames.UnitOrSequence(recipe, handoff.SourceUnitId, null), ScreenNames.UnitOrSequence(recipe, handoff.DestinationUnitId, null),
                Position(handoff.PositionId), T(handoff.Action == "Placed" ? "RunHistory.Material.Placed" : "RunHistory.Material.Picked"),
                handoff.RobotId is null ? T("RunHistory.Missing") : ScreenNames.DeviceName(recipe, handoff.RobotId)));
        return string.Join("\n", lines);
    }

    public RelayCommand ClearSearchCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand RetrySaveCommand { get; }
    public RelayCommand OpenCameraSettingsCommand { get; }

    /// <summary>검사 연동 모듈이 관찰한 요청을 보관할 기록에 채운다. 바꿀 것이 없으면 기록의 값이다.</summary>
    internal Func<MachineRunRecord, IReadOnlyList<RunRequestRecord>?>? ReadInspectionRequests { get; set; }

    internal void StartRecording(ChannelReader<MachineRunRecord> reader, Func<RunCylinderStopRecord, Task<CylinderStopSignals?>?>? observeCylinderReset = null) =>
        _recordingTask = ConsumeAsync(reader, observeCylinderReset);
    internal Task<RunCaptureRecord> ReadCaptureSourceAsync(string? projectPath, RunCaptureRecord capture, CancellationToken token) => RunCaptureSources.ReadAsync(projectPath, capture, token);
    internal Task RecordingCompletion => _recordingTask;

    internal virtual void LoadProject()
    {
        _followLatestRecipeId = null;
        SearchText = string.Empty;
        _sessionRunIds.Clear();
        _sessionRecipeId = null;
        NotifySessionRun();
        if (Runs.Any(run => run.Record.RecipeId != _project().Id)) { Runs.Clear(); Selected = null; OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(LatestRunStatusText)); }
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_disposed || IsBusy) return;
        IsBusy = true;
        var recipeId = _project().Id;
        try
        {
            await _storeGate.WaitAsync();
            RunRecordReadResult result;
            try
            {
                result = await _store.ReadAsync(recipeId);
                var removed = PruneOldRecords(recipeId, result.Records.Select(record => record.Id), null);
                if (removed.Count > 0)
                    result = result with { Records = result.Records.Where(record => !removed.Contains(record.Id)).ToArray() };
            }
            finally { _storeGate.Release(); }
            if (_disposed || recipeId != _project().Id) return;
            var selectedId = Selected?.Record.Id;
            var compared = ComparedRun;
            var followLatest = _followLatestRecipeId == recipeId;
            Runs.Clear();
            foreach (var record in result.Records) Runs.Add(new(record));
            foreach (var record in _pending.Values.Where(record => record.RecipeId == recipeId && !result.Records.Any(saved => saved.Id == record.Id))) Runs.Insert(0, new(record));
            Selected = Runs.FirstOrDefault(run => run.Record.Id == selectedId) ?? Runs.FirstOrDefault();
            if (followLatest) SelectLatestSessionRun();
            ComparedRun = compared is null ? null : ComparisonRuns.FirstOrDefault(run =>
                compared.IsRestored ? ReferenceEquals(run, compared) : !run.IsRestored && run.Record.Id == compared.Record.Id);
            StatusText = result.Errors.Count > 0 ? T("RunHistory.ReadFailed") + " " + string.Join(Environment.NewLine, result.Errors)
                : HasPendingSaves ? T("RunHistory.SaveFailed") : string.Empty;
            OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(LatestRunStatusText));
        }
        catch (Exception exception) { ReportError(exception); }
        finally { IsBusy = false; if (!_disposed && recipeId != _project().Id) _ = RefreshAsync(); }
    }

    internal async Task RetrySaveAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try { foreach (var record in _pending.Values.ToArray()) await ArchiveAsync(record, enrich: false); }
        finally { IsBusy = false; InvalidateCommands(); }
    }

    internal async Task ConsumeAsync(ChannelReader<MachineRunRecord> reader, Func<RunCylinderStopRecord, Task<CylinderStopSignals?>?>? observeCylinderReset)
    {
        await foreach (var record in reader.ReadAllAsync().ConfigureAwait(false))
        {
            await ArchiveAsync(record, enrich: true).ConfigureAwait(false);
            if (record.CylinderStop is { } stop && observeCylinderReset?.Invoke(stop) is { } observation
                && await observation.ConfigureAwait(false) is { } reset)
                await ArchiveCylinderResetAsync(record.RecipeId, record.Id, reset).ConfigureAwait(false);
        }
    }

    internal async Task ArchiveCylinderResetAsync(string recipeId, string runId, CylinderStopSignals reset)
    {
        try
        {
            await _storeGate.WaitAsync().ConfigureAwait(false);
            try { await _store.SaveCylinderResetAsync(recipeId, runId, reset).ConfigureAwait(false); }
            finally { _storeGate.Release(); }
            await _dispatch(() => Runs.FirstOrDefault(run => run.Record.RecipeId == recipeId && run.Record.Id == runId)
                ?.ApplyCylinderReset(reset)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await _dispatch(() => ReportError(exception)).ConfigureAwait(false);
        }
    }

    internal async Task ArchiveAsync(MachineRunRecord record, bool enrich)
    {
        var prepared = record;
        try
        {
            if (enrich)
            {
                await _dispatch(() =>
                {
                    prepared = record with
                    {
                        Inspections = _inspections(record),
                        Requests = ReadInspectionRequests is { } read ? read(record) : record.Requests
                    };
                }).ConfigureAwait(false);
                prepared = await RunCaptureSources.PreserveAsync(prepared).ConfigureAwait(false);
            }
            await _storeGate.WaitAsync().ConfigureAwait(false);
            IReadOnlyCollection<string> pruned = [];
            try
            {
                await _store.SaveAsync(prepared).ConfigureAwait(false);
                // 저장 직후 보관 수를 넘은 오래된 기록을 지운다. 방금 저장한 기록은 항상 남긴다.
                // Counting cannot identify a deletion candidate, but it can rule out overflow without decoding every capture.
                if (KeepCount?.Invoke() is int keep && keep > 0 &&
                    (_store.CountRecords(record.RecipeId) is not int count || count > keep))
                {
                    var ids = await ReadRetentionIdsAsync(record.RecipeId).ConfigureAwait(false);
                    pruned = PruneOldRecords(record.RecipeId, ids, record.Id);
                }
            }
            finally { _storeGate.Release(); }
            await _dispatch(() =>
            {
                var followLatest = _followLatestRecipeId == record.RecipeId;
                _pending.Remove(record.Id);
                foreach (var entry in Runs.Where(run => pruned.Contains(run.Record.Id)).ToArray()) Runs.Remove(entry);
                if (Selected is not null && !Runs.Contains(Selected)) Selected = Runs.FirstOrDefault();
                if (!_disposed && _project().Id == record.RecipeId)
                {
                    AddSessionRun(record);
                    if (!Runs.Any(run => run.Record.Id == record.Id)) Runs.Insert(0, new(prepared));
                    if (followLatest) SelectLatestSessionRun();
                    else if (Selected is null) Selected = Runs.FirstOrDefault();
                    StatusText = IsSessionOnly ? string.Empty : T("RunHistory.Saved");
                    OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(LatestRunStatusText));
                }
                InvalidateCommands();
            }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await _dispatch(() =>
            {
                var followLatest = _followLatestRecipeId == record.RecipeId;
                _pending[record.Id] = prepared;
                if (!_disposed && _project().Id == record.RecipeId) AddSessionRun(record);
                if (!_disposed && _project().Id == record.RecipeId && !Runs.Any(run => run.Record.Id == record.Id)) Runs.Insert(0, new(prepared));
                if (!_disposed && _project().Id == record.RecipeId && followLatest) SelectLatestSessionRun();
                StatusText = T("RunHistory.SaveFailed") + " " + record.RecipeName + " · " + exception.Message;
                _reportFailure(StatusText);
                OnPropertyChanged(nameof(IsEmpty)); OnPropertyChanged(nameof(LatestRunStatusText));
                InvalidateCommands();
            }).ConfigureAwait(false);
        }
    }

    internal virtual async Task<IReadOnlyList<string>> ReadRetentionIdsAsync(string recipeId) =>
        (await _store.ReadAsync(recipeId).ConfigureAwait(false)).Records.Select(item => item.Id).ToArray();

    // 유효한 기록 ID는 최신순. 저장 대기(_pending) 기록과 keepId는 지우지 않는다. 호출자가 _storeGate를 잡고 있어야 한다.
    private IReadOnlySet<string> PruneOldRecords(string recipeId, IEnumerable<string> ids, string? keepId)
    {
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var keep = KeepCount?.Invoke() ?? 0;
        if (keep <= 0) return removed;
        foreach (var id in ids.Skip(keep))
        {
            if (id == keepId || _pending.ContainsKey(id)) continue;
            try { _store.Delete(recipeId, id); removed.Add(id); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { continue; }
        }
        return removed;
    }

    internal bool CanOpenCameraSettings(object? parameter) => !_disposed && !IsBusy && _canApply()
        && Selected is not null && Runs.Contains(Selected) && Selected.Record.RecipeId == _project().Id
        && parameter is RunCaptureRecord capture && ReferenceEquals(capture, SelectedCapture)
        && Selected.Record.Captures.Any(item => ReferenceEquals(item, capture)) && _canOpenCameraSettings(capture);

    public virtual void InvalidateCommands()
    {
        OpenCameraSettingsCommand.RaiseCanExecuteChanged();
        _openProductExitCommand?.RaiseCanExecuteChanged();
        ClearSearchCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged(); RetrySaveCommand.RaiseCanExecuteChanged();
        // 'NG인 이유' 카드의 [비전 설정에서 기준 보기 →]는 OpenCameraSettingsCommand와 같은 조건을 쓰므로 같은 시점에 다시 판단한다.
        _showNgCaptureCommand?.RaiseCanExecuteChanged(); _openNgCaptureInVisionCommand?.RaiseCanExecuteChanged();
    }

    public virtual void RefreshLocalization()
    {
        foreach (var entry in Runs) entry.RefreshLocalization();
        if (Selected is { } selected) _captureThumbnails = RelabelCaptureThumbnails(selected, _captureThumbnails);
        RefreshSearch();
        ChangedSelection();
        OnPropertyChanged(nameof(CaptureDescription));
        OnPropertyChanged(nameof(CaptureReadingText));
        OnPropertyChanged(nameof(CaptureImageStatusText));
        OnPropertyChanged(nameof(LatestRunStatusText));
        NotifySessionRun();
    }

    internal void ChangedSelection()
    {
        OutcomeSummary = Selected is { } entry ? new(entry.Record, _appliedRecipe) : null;
        RefreshAnalysis();
        foreach (var name in new[] { nameof(Products), nameof(CaptureThumbnails), nameof(SelectedCaptureThumbnail), nameof(HasProducts), nameof(CaptureImageStatusText), nameof(GoalSummaryText), nameof(HasGoalSummary) }) OnPropertyChanged(name);
        InvalidateCommands();
        OnSelectionNotified();
        _openCaptureInVisionCommand?.RaiseCanExecuteChanged();
        NotifyHeadline();
    }

    internal static MachineProjectDocument? LoadAppliedRecipe(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return new ProjectDocumentStore().Load(json); }
        catch (Exception exception) when (exception is JsonException or ProjectDocumentLoadException) { return null; }
    }

    internal void AddSessionRun(MachineRunRecord record)
    {
        if (_sessionRecipeId != record.RecipeId) { _sessionRunIds.Clear(); _sessionRecipeId = record.RecipeId; }
        if (!_sessionRunIds.Contains(record.Id)) _sessionRunIds.Add(record.Id);
        NotifySessionRun();
    }

    // 레시피를 고치면 화면의 "이번 세션 실행" 연결만 끊는다. Runs와 저장된 기록은 그대로 둔다.
    internal void ForgetSessionRuns()
    {
        _followLatestRecipeId = null;
        _sessionRunIds.Clear();
        _sessionRecipeId = null;
        NotifySessionRun();
    }

    internal void NotifySessionRun()
    {
        OnPropertyChanged(nameof(HasProductExitStep));
        foreach (var name in new[] { nameof(HasSessionRun), nameof(SessionRunNumberText), nameof(SessionRunStripText), nameof(SessionRunProductText), nameof(HasSessionRunTruthMismatch), nameof(SessionRunCountsText), nameof(SessionRunCount), nameof(SessionRunOutcomeText), nameof(SessionRunStateText), nameof(LatestAlarmStopCount), nameof(HasLatestAlarmStop), nameof(LatestAlarmStopText), nameof(PastAlarmStopNoteText), nameof(HasPastAlarmStopNote) }) OnPropertyChanged(name);
    }

    internal void OnRunsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 기록 번호 = 오래된 기록부터 1(Runs는 최신 먼저). 결과 창 제목 "실행 #N 결과"와 목록 · 삭제 확인 · 제품 번호가 같은 번호를 쓴다.
        // shortcut: 번호를 저장하지 않으므로 보관 수를 넘은 옛 기록을 지우면 남은 기록 번호가 당겨진다. 기록에 실행 번호를 저장하게 되면 그 값으로 바꾼다.
        for (var index = 0; index < Runs.Count; index++) Runs[index].Number = Runs.Count - index;
        NotifySessionRun();
        RefreshAnalysis();
        InvalidateCommands();
    }

    internal bool MatchesSearch(RunHistoryEntry entry)
    {
        var query = SearchText.Trim();
        var record = entry.Record;
        return query.Length == 0 || new[] { record.Id, entry.RunText, record.RecipeName, entry.Outcome, record.Scope }
            .Concat(record.Faults).Any(value => value?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    internal void RefreshSearch()
    {
        // Filtering hides rows; it must not discard the selected record or its pending draft.
        _refreshingSearch = true;
        try { VisibleRuns.Refresh(); }
        finally { _refreshingSearch = false; }
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(HasNoSearchMatches));
    }

    internal void OnVisibleRunsChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnPropertyChanged(nameof(HasNoSearchMatches));

    internal void ReportError(Exception exception)
    {
        StatusText = T("RunHistory.OperationFailed") + " " + exception.Message;
        _reportFailure(StatusText);
    }
    internal static string T(string key) => OpenVisionLanguageService.T(key);

    // 기록 당시 레시피(적용 레시피 JSON)를 먼저 쓰고, 없으면 같은 레시피일 때만 지금 프로젝트를 쓴다. 이름 · 번호 표시에만 쓴다.
    internal MachineProjectDocument? RecipeOf(RunHistoryEntry? entry)
    {
        if (entry is null) return null;
        if (entry.AppliedRecipe is { } applied) return applied;
        var project = _project();
        return entry.Record.RecipeId == project.Id && !string.IsNullOrWhiteSpace(entry.Record.RecipeId) ? project : null;
    }

    internal IReadOnlyList<OpenVisionLab.Machine.Core.Devices.DeviceDefinition> DevicesOf(RunHistoryEntry? entry) => RecipeOf(entry)?.Devices ?? [];

    // 역할 실습 R1(2026-12-06): 카메라 이름은 장치 정의의 기본 이름("2D Camera 1") 대신 기록 레시피의 화면 이름(장비 배치에서 지은 부품 이름 · 태그)이다.
    internal string RecordCameraName(RunHistoryEntry? entry, string cameraId) => RecipeOf(entry) is { } recipe
        ? RunResultSummaryViewModel.CameraName(recipe, cameraId)
        : RunResultSummaryViewModel.CameraName(Array.Empty<OpenVisionLab.Machine.Core.Devices.DeviceDefinition>(), cameraId);

    internal RunCaptureDisplay[] CreateCaptureThumbnails(RunHistoryEntry entry)
    {
        var record = entry.Record;
        var recipe = RecipeOf(entry);
        var devices = DevicesOf(entry);
        var captures = RunCaptureDisplay.InRecordedOrder(record.Captures);
        var cameraLabels = RunCaptureDisplay.CameraLabels(captures, id => RecordCameraName(entry, id));
        return captures.Select(capture => RunCaptureDisplay.CreateForResult(capture) with
        {
            CameraName = cameraLabels[capture],
            ProductText = capture.ProductId is null ? null : ScreenNames.Product(record, capture.ProductId, entry.Number, recipe),
            LocationText = capture.SequenceLocation is { } location
                ? $"{ScreenNames.UnitOrSequence(recipe, location.UnitId, location.SequenceId)} / {ScreenNames.Step(recipe, location.SequenceId, location.StepId)} · {location.Cycle}.{location.Occurrence}"
                : null,
        }).ToArray();
    }

    internal RunCaptureDisplay[] RelabelCaptureThumbnails(RunHistoryEntry entry, IReadOnlyList<RunCaptureDisplay> thumbnails)
    {
        var devices = DevicesOf(entry);
        var labels = RunCaptureDisplay.CameraLabels(RunCaptureDisplay.InRecordedOrder(entry.Record.Captures), id => RecordCameraName(entry, id));
        return thumbnails.Select(capture => capture with { CameraName = labels[capture.Record] }).ToArray();
    }

    // 촬영 설명: 카메라 · 제품 · 이미지 정보와 기록된 픽셀 판독. 촬영 ID · SHA-256은 도움말에만 둔다.
    internal string DescribeCapture(RunCaptureRecord? capture) => capture is null ? T("RunHistory.Missing")
        : $"{CaptureCamera(capture)} · {ScreenNames.Capture(capture.AcquisitionId)}\n{CaptureProduct(capture) ?? T("RunHistory.Missing")} · {capture.PixelFormat ?? T("RunHistory.Missing")} · {capture.Width?.ToString(CultureInfo.CurrentCulture) ?? T("RunHistory.Missing")}×{capture.Height?.ToString(CultureInfo.CurrentCulture) ?? T("RunHistory.Missing")}\n{CaptureIssue(capture)}"
            + (capture.IndustrialSampleKey is { } specimen
                ? "\n" + string.Format(CultureInfo.CurrentCulture, T("Camera.Industry.Record"), IndustrialSamplePickerViewModel.FormatSelection(specimen)) : "")
            + (ApprovedCameraInputPresentation.ProductSampleText(capture) is { } sample ? "\n" + sample : "")
            + (ApprovedCameraInputPresentation.HeightResultText(capture) is { } height ? "\n" + height : "")
            + (PixelInspectionPresentation.Describe(capture, includeCoordinateFrame: false) is { } reading ? "\n" + reading : "");

    internal string CaptureCamera(RunCaptureRecord capture) =>
        CaptureThumbnails.Concat(ComparedCaptureThumbnails).FirstOrDefault(item => ReferenceEquals(item.Record, capture))?.CameraLabel
        ?? RunResultSummaryViewModel.CameraName(_project(), capture.CameraId);

    internal string? CaptureProduct(RunCaptureRecord capture) =>
        CaptureThumbnails.Concat(ComparedCaptureThumbnails).FirstOrDefault(item => ReferenceEquals(item.Record, capture))?.ProductText;

    internal static string? DescribeCaptureTip(RunCaptureRecord? capture) => capture is null ? null
        : string.Join("\n", new[] { capture.AcquisitionId, capture.ProductId, capture.ContentSha256 }.Where(value => !string.IsNullOrEmpty(value)));
    public string? CaptureDescriptionTip => DescribeCaptureTip(SelectedCapture);

    internal static string? CaptureIssue(RunCaptureRecord capture) => capture.HeightMapMeasurement?.NotMeasurableReason is { } reason
        ? ApprovedCameraInputPresentation.HeightValidityText(capture.HeightMapMeasurement) + " · " + T("Camera.HeightMap.NotMeasurable." + reason)
        : capture.ImageError;


    public virtual void Dispose()
    {
        _disposed = true;
        Runs.CollectionChanged -= OnRunsChanged;
        VisibleRuns.CollectionChanged -= OnVisibleRunsChanged;
        _captureThumbnails = [];
    }

    internal RelayCommand? _openCaptureInVisionCommand;

    /// <summary>(촬영, 실행 ID)를 비전 검사 화면에서 기준 이미지 · 촬영 · 검사와 함께 보인다. MainViewModel이 넣는다.</summary>
    internal Action<RunCaptureRecord, string>? OpenCaptureInVision { get; set; }

    /// <summary>시안 openInputCap: 선택 촬영을 비전 검사 화면에서 기준 이미지 · 촬영 · 검사와 함께 본다(그 촬영을 고정 표시).</summary>
    public RelayCommand OpenCaptureInVisionCommand => _openCaptureInVisionCommand ??= new(_ =>
    {
        if (Selected is { } entry && SelectedCapture is { } capture && CanOpenCameraSettings(capture)) OpenCaptureInVision?.Invoke(capture, entry.Record.Id);
    }, _ => OpenCaptureInVision is not null && SelectedCapture is { } capture && CanOpenCameraSettings(capture));

    internal bool IsSameRecipe => Selected is { } entry && entry.Record.RecipeId == _project().Id;

    /// <summary>시안 processGoalReport 요약 "검증 목표 n개 · 달성 a · 미달 b · 확인 필요 c"(+ 미달 이유 한 줄). 유닛이 없으면 빈 문자열.</summary>
    public string GoalSummaryText
    {
        get
        {
            if (Selected?.Record is not { } record) return string.Empty;
            var counts = ProcessGoalDisplay.Count(record, _appliedRecipe);
            if (counts.Total == 0) return string.Empty;
            var text = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Goal.Summary"), counts.Total, counts.Pass, counts.Fail, counts.Review);
            return counts.Why.Length > 0 ? text + " · " + counts.Why : text;
        }
    }

    public bool HasGoalSummary => GoalSummaryText.Length > 0;

    // 기록 모듈의 파생 형식이 채우는 자리.
    /// <summary>고른 실행의 레시피를 읽은 뒤, 촬영 목록을 만들기 전.</summary>
    internal virtual void OnRunSelecting(RunHistoryEntry? value) { }
    internal virtual void OnRunSelected() { }
    internal virtual void OnSelectedCaptureChanged() { }
    /// <summary>비교 대상을 다시 맞춘다. 실행 목록이 바뀌거나 고른 실행이 바뀔 때 부른다.</summary>
    internal virtual void RefreshAnalysis() { }
    internal virtual void OnSelectionNotified() { }
    internal virtual bool HasUnfinishedChange => false;
    internal virtual bool TryOpenUnitEventRange(MachineRunRecord record, RunUnitEventRange range) => false;
    internal virtual bool TrySelectComparison(MachineProjectDocument document, string projectPath, string baselineRunId, string selectedRunId) => false;
    public virtual IReadOnlyList<RunHistoryEntry> ComparisonRuns => [];
    public virtual RunHistoryEntry? ComparedRun { get => null; set { } }
    public virtual bool HasComparison => false;
    public virtual IReadOnlyList<RunCaptureDisplay> ComparedCaptureThumbnails => [];
}

public sealed class RunHistoryEntry(MachineRunRecord record) : ViewModelBase
{
    private int _number;
    private MachineProjectDocument? _appliedRecipe;
    private bool _appliedRecipeLoaded;

    public MachineRunRecord Record { get; private set; } = record;
    internal bool IsRestored { get; init; }
    public bool HasCylinderStopText => Record.CylinderStop is not null
        || Record is { Outcome: "Faulted", HeightAcquisitionFault: null }
            && CylinderStopPresentation.IsCylinderWait(AppliedRecipe, Record.FaultSequenceId, Record.FaultStepId);
    public string CylinderStopText => HasCylinderStopText ? CylinderStopPresentation.Describe(Record.CylinderStop, AppliedRecipe) : string.Empty;

    internal void ApplyCylinderReset(CylinderStopSignals reset)
    {
        if (Record.CylinderStop is not { } stop) return;
        Record = Record with { CylinderStop = stop with { AfterReset = reset } };
        OnPropertyChanged(nameof(CylinderStopText));
    }
    public string Title => Record.StartedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
    /// <summary>기록 ID(GUID). 선택 · 비교 · 삭제의 키와 도움말에만 쓰고 화면 글에는 쓰지 않는다.</summary>
    public string RunId => Record.Id;
    /// <summary>기록 번호(오래된 기록부터 1). RunHistoryViewModel이 목록이 바뀔 때 매긴다. 0이면 번호 없음("실행").</summary>
    public int Number
    {
        get => _number;
        internal set
        {
            if (!SetProperty(ref _number, value)) return;
            foreach (var name in new[] { nameof(RunText), nameof(RunLabel), nameof(NumberedOutcome), nameof(SelectionText), nameof(Summary) }) OnPropertyChanged(name);
        }
    }
    /// <summary>"실행 #3".</summary>
    public string RunText => ScreenNames.Run(Number);
    /// <summary>"실행 #3 · 2026-12-03 16:57:46"(삭제 확인 · 비교 머리).</summary>
    public string RunLabel => IsRestored
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.RestoredLabel"), Title)
        : ScreenNames.RunAt(Number, Record.StartedAtUtc);
    /// <summary>목록 카드 굵은 줄 "실행 #3 · 정상 완료"(시안 H:6522 "실행 #n · 상태").</summary>
    public string NumberedOutcome => RunText + " · " + Outcome;
    /// <summary>목록 카드 도움말 "원래 ID: …"(지원 · 진단용).</summary>
    public string? RunIdTip => ScreenNames.IdTip(Record.Id);
    public string SelectionText => $"{RunLabel} · {Outcome}";
    public string Outcome => OpenVisionLanguageService.T("RunHistory." + Record.Outcome);
    // 실행 기록 목록 항목의 접근성 이름은 항목의 ToString이다. 형식 이름("…ViewModel.RunHistoryEntry") 대신 "실행 #n · 시각 · 상태"를 돌려준다(역할 검증 2회차).
    public override string ToString() => SelectionText;
    /// <summary>실행 당시 레시피(AppliedRecipeJson). 이름 · 번호 표시에만 쓰며 처음 읽을 때 한 번만 푼다. 없거나 읽지 못하면 null.</summary>
    internal MachineProjectDocument? AppliedRecipe
    {
        get
        {
            if (!_appliedRecipeLoaded) (_appliedRecipe, _appliedRecipeLoaded) = (RunHistoryViewModel.LoadAppliedRecipe(Record.AppliedRecipeJson), true);
            return _appliedRecipe;
        }
    }
    // 실행 범위는 시퀀스 ID 대신 유닛 이름, 둘째 줄은 기록 ID 대신 "실행 #N".
    public string Summary => $"{Outcome} · {ScreenNames.Scope(AppliedRecipe, Record.Scope)}\n{Record.RecipeName} · {RunText}\n{OpenVisionLanguageService.T("RunHistory.Target")}: {Record.TargetFeedCount?.ToString(CultureInfo.CurrentCulture) ?? OpenVisionLanguageService.T("RunHistory.Missing")} · {OpenVisionLanguageService.T("RunHistory.ActualFeed")}: {Record.ActualFeedCount?.ToString(CultureInfo.CurrentCulture) ?? OpenVisionLanguageService.T("RunHistory.Missing")} · {OpenVisionLanguageService.T("RunHistory.Product")} {Record.Products.Count} · {OpenVisionLanguageService.T("RunHistory.Images")} {Record.Captures.Count}\n{Record.StartedAtUtc.LocalDateTime:g} → {Record.EndedAtUtc.LocalDateTime:g}\n{Record.BuildIdentity ?? OpenVisionLanguageService.T("RunHistory.Missing")}"
        + (HeightFaultText is { } fault ? $"\n{fault}" : string.Empty);
    internal string? HeightFaultText => Record.HeightAcquisitionFault is { } fault
        ? ApprovedCameraInputPresentation.HeightFaultText(AppliedRecipe, fault) : null;
    internal RunCaptureRecord? HeightFaultCapture => Record.HeightAcquisitionFault is { } fault
        ? Record.Captures.FirstOrDefault(capture => capture.CameraId == fault.CameraId && capture.AcquisitionId == fault.AcquisitionId
            && capture.ProductId == fault.ProductId && capture.HeightMapMeasurement == fault.Measurement)
        : null;
    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(CylinderStopText));
        OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(Outcome)); OnPropertyChanged(nameof(Summary)); OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(RunText)); OnPropertyChanged(nameof(RunLabel)); OnPropertyChanged(nameof(NumberedOutcome));
    }
}

public sealed record RunProductDisplay(RunProductRecord Record, IReadOnlyList<RunCaptureRecord>? Captures = null, string? PusherName = null)
{
    public string MaterialTraceText { get; init; } = "";
    public bool HasMaterialTrace => MaterialTraceText.Length > 0;
    /// <summary>제품 번호 칸(R〈실행 번호〉-WP〈순번〉 · FIX-〈유닛〉, ScreenNames.Product). 지정하지 않으면 제품 이름 또는 "미기록".</summary>
    public string ProductNumber { get; init; } = string.IsNullOrWhiteSpace(Record.Name) ? OpenVisionLanguageService.T("RunHistory.Missing") : ScreenNames.WorkpieceName(Record.Name);
    /// <summary>제품 번호 칸 도움말 "원래 ID: …".</summary>
    public string? ProductIdTip => ScreenNames.IdTip(Record.Id);
    /// <summary>카메라 ID → 화면 이름(이름 · 태그). 없는 카메라는 "레시피에 없는 장치".</summary>
    public IReadOnlyDictionary<string, string>? CameraNames { get; init; }
    /// <summary>유닛 칸: 유닛 ID 대신 레시피의 유닛 이름(사용자 지시 2026-12-03, 내부 키 노출 금지). 유닛이 없으면 "미기록".</summary>
    public string? UnitText { get; init; }
    // 촬영별 판정은 제품의 최종 판정과 별개다. 재촬영도 발생순으로 남기고 같은 제품·카메라의 회차를 구분한다.
    public string CameraVerdicts
    {
        get
        {
            if (Captures is not { Count: > 0 }) return "—";
            var captures = RunCaptureDisplay.InRecordedOrder(Captures);
            var labels = RunCaptureDisplay.CameraLabels(captures, id => CameraNames?.GetValueOrDefault(id) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice"));
            return string.Join("\n", captures.Select(capture => labels[capture] + " " + (capture.Verdict ?? OpenVisionLanguageService.T("RunHistory.Missing"))
                + (PixelInspectionPresentation.Describe(capture) is { } reading ? " · " + reading : "")));
        }
    }
    public string HeightNgReason
    {
        get
        {
            var captures = RunCaptureDisplay.InRecordedOrder(Captures ?? []);
            var labels = RunCaptureDisplay.CameraLabels(captures, id => CameraNames?.GetValueOrDefault(id) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice"));
            return RunResultSummaryViewModel.HeightNgReasons(captures, capture => labels[capture]);
        }
    }
    public bool HasHeightNgReason => HeightNgReason.Length > 0;
    // 시안 C 4차(한 줄 행): [판정] · [2D 검사] · [높이 편차]는 점 + 글 요약(RunResultHeadline), 카메라별 이름 · 판정과 높이 NG 이유는 칸 도움말(CameraTip)이 보인다.
    /// <summary>카메라 ID → 화면 태그(CAM-02). [2D 검사] 칸의 NG 카메라 표시에 쓴다.</summary>
    public IReadOnlyDictionary<string, string>? CameraTags { get; init; }
    /// <summary>이 제품을 찍던 2D 촬영 스텝에서 실행이 알람으로 멈췄으면 그 카메라 ID(RunResultHeadline.FailedTwoDCaptureCamera). 없으면 null.</summary>
    public string? FailedCaptureCameraId { get; init; }
    public bool IsInspectionNotApplicable { get; init; }
    public bool IsArchivedOkWithoutEvidence { get; init; }
    public RunResultCell VerdictCell => Record.Verdict switch
    {
        "OK" when IsArchivedOkWithoutEvidence => new(OpenVisionLanguageService.T("RunOutcome.ArchivedOk")),
        null or "" when IsInspectionNotApplicable => new(OpenVisionLanguageService.T("RunOutcome.VerdictNotApplicable")),
        _ => RunResultHeadline.VerdictCell(Record.Verdict),
    };
    public RunResultCell Check2D => RunResultHeadline.Check2D(Captures ?? [], id => CameraTags?.GetValueOrDefault(id) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice"), FailedCaptureCameraId);
    public RunResultCell HeightCheck => RunResultHeadline.HeightCheck(Captures ?? []);
    public string CameraTip => HasHeightNgReason ? CameraVerdicts + "\n" + HeightNgReason : CameraVerdicts;
    /// <summary>[택트] 칸: 앞 제품 배출부터 이 제품 배출까지(RunResultHeadline.ProductTacts). 지정하지 않으면 "—".</summary>
    public RunResultCell Tact { get; init; } = new("—");
    /// <summary>[정답] 칸: 기록 정답과 판정 대조(RunResultHeadline.TruthCell). 지정하지 않으면 "—".</summary>
    public RunResultCell TruthCell { get; init; } = new("—");
    // R5ZJ3: 푸셔가 민 제품은 배출 칸에 푸셔 이름을 함께 보인다(푸셔 기록이 없으면 배출 경로 그대로).
    public string ExitText => Record.ExitRoute is null ? OpenVisionLanguageService.T("RunHistory.Missing")
        : PusherName is null ? RunResultSummaryViewModel.ExitRouteText(Record.ExitRoute) : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.ExitPushed"), PusherName, RunResultSummaryViewModel.ExitRouteText(Record.ExitRoute));
    public string Name => string.IsNullOrEmpty(Record.Name) ? OpenVisionLanguageService.T("RunHistory.Missing") : ScreenNames.WorkpieceName(Record.Name);
    public string State => OpenVisionLanguageService.T("RunHistory.State." + Record.State);
    // NgSample이 null인 옛 기록은 빈 칸.
    public string FeedKindText => Record.NgSample switch { true => OpenVisionLanguageService.T("RunHistory.FeedKind.Ng"), false => OpenVisionLanguageService.T("RunHistory.FeedKind.Normal"), _ => string.Empty };
}

public sealed record RunCaptureDisplay(RunCaptureRecord Record, ImageSource? Image)
{
    /// <summary>장치 이름(카메라 고르기 탭 글자). 지정하지 않으면 저장된 카메라 ID.</summary>
    public string? CameraName { get; init; }
    public string CameraLabel => string.IsNullOrWhiteSpace(CameraName) ? Record.CameraId : CameraName;
    /// <summary>제품 번호(ScreenNames.Product). 결과 기록 화면이 채운다. 제품이 없는 촬영이면 null.</summary>
    public string? ProductText { get; init; }
    /// <summary>"유닛 / #번호 스텝 · 사이클.회차". 결과 기록 화면이 채운다. 기록에 위치가 없으면 null.</summary>
    public string? LocationText { get; init; }
    /// <summary>"촬영 N"(촬영 ID 끝 번호).</summary>
    public string CaptureText => ScreenNames.Capture(Record.AcquisitionId);
    /// <summary>도움말: 원래 촬영 ID.</summary>
    public string? AcquisitionIdTip => ScreenNames.IdTip(Record.AcquisitionId);

    internal static IReadOnlyList<RunCaptureRecord> InRecordedOrder(IEnumerable<RunCaptureRecord> source)
    {
        var captures = source.ToArray();
        return captures.All(capture => capture.SequenceLocation is not null)
            ? captures.OrderBy(capture => capture.SequenceLocation!.AcceptedOrder).ToArray()
            : captures.All(capture => capture.Tick > 0) ? captures.OrderBy(capture => capture.Tick).ToArray() : captures;
    }

    internal static string OccurrenceText(int occurrence) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.CaptureOccurrence"), occurrence);

    internal static IReadOnlyDictionary<RunCaptureRecord, string> CameraLabels(IReadOnlyList<RunCaptureRecord> captures, Func<string, string> cameraName)
    {
        var labels = new Dictionary<RunCaptureRecord, string>(ReferenceEqualityComparer.Instance);
        foreach (var group in captures.GroupBy(capture => (capture.ProductId, capture.CameraId)))
        {
            var repeated = group.Count() > 1;
            var occurrence = 0;
            foreach (var capture in group)
                labels[capture] = cameraName(capture.CameraId) + (repeated ? " · " + OccurrenceText(++occurrence) : string.Empty);
        }
        return labels;
    }

    internal static RunCaptureDisplay CreateForResult(RunCaptureRecord capture) => new(capture, CaptureImages.CreateForResult(capture));

    internal static RunCaptureDisplay Create(RunCaptureRecord capture) => new(capture, CaptureImages.Create(capture));
}

