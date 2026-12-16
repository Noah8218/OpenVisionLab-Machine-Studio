using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Persistence.History;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Camera-scoped display selection. It never writes runtime cameras, recording state, or project settings.</summary>
public sealed class CameraFrameSelectionViewModel : ViewModelBase, IDisposable, IStudioCaptureFrames
{
    private readonly Func<string?, RunCaptureRecord, CancellationToken, Task<RunCaptureRecord>> _readSource;

    // 원본 읽기는 .NET 예외 원문(영어, 전체 경로)을 오류로 돌려준다. 화면 가운데와 상세에는 원인과 고칠 방법을 현재 언어로 보여 준다
    // (2026-12-03: 파일이 없는데 "손상되었거나 지원하지 않는 형식"으로 보이던 것을 고침). 없는 파일 · 바뀐 파일만 따로 안내하고 그 밖의 오류는 원문을 덧붙인다.
    internal static string DescribeSourceReadError(string? projectPath, string relativePath, string error)
    {
        if (error == RunCaptureSources.SourceChangedMessage)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("이미지를 표시할 수 없습니다. {0} 파일이 촬영 때와 다릅니다. 촬영 당시 파일로 되돌리거나 다시 촬영하세요."), relativePath);
        if (RunCaptureSources.IsSourceMissing(projectPath, relativePath))
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("이미지를 표시할 수 없습니다. 레시피 폴더에 {0} 파일이 없습니다. 파일을 그 위치로 되돌리거나 다른 프레임을 고르세요."), relativePath);
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("이미지를 표시할 수 없습니다. {0} 파일을 읽지 못했습니다: {1}"), relativePath, error);
    }
    private readonly Dictionary<string, CameraFrameOption> _pins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunCaptureRecord> _loaded = new(StringComparer.Ordinal);
    private readonly Dictionary<RunCaptureSnapshot, CameraFrameOption> _activeOptions = new();
    private readonly Dictionary<string, CameraFrameOption> _lastFrames = new(StringComparer.Ordinal);
    private CameraFrameOption _automatic = new(string.Empty);
    private CameraFrameOption? _displayed;
    private CameraFrameOption? _live;
    private CameraCaptureSelection? _inspectionInput;
    private CancellationTokenSource? _loading;
    private string? _projectId;
    private string? _cameraId;
    private string? _scopePath;
    private string _sessionId = string.Empty;
    private long _revision;
    private long _generation;
    private string? _activeRunId;
    private long _selectionRevision;
    private bool _disposed;
    private CameraCaptureFrameKey? _renderedKey;
    private CameraCaptureFrameKey? _loadingKey;
    private VirtualCameraSnapshot? _liveSource;
    private CameraCaptureFrameKey? _pendingKey;
    private string? _readError;
    private RelayCommand? _selectFrameCommand;
    private RelayCommand? _pinDisplayedFrameCommand;
    private (string CameraId, string AcquisitionId)? _manualCapture;

    /// <summary>실행 ID → 세션 실행 번호. null이거나 번호가 없으면 실행 ID를 그대로 보인다.</summary>
    internal Func<string, int?>? RunNumber { get; set; }

    internal CameraFrameSelectionViewModel(Func<string?, RunCaptureRecord, CancellationToken, Task<RunCaptureRecord>>? readSource = null) =>
        _readSource = readSource ?? ((_, capture, _) => Task.FromResult(capture with { ImageError = T("Camera.FrameBytesUnavailable") }));

    public event EventHandler? SelectionChanged;
    public IReadOnlyList<CameraFrameOption> Options { get; private set; } = ReadOnlyObservableCollection<CameraFrameOption>.Empty;
    public CameraFrameOption SelectedOption
    {
        get => _cameraId is not null && _pins.TryGetValue(_cameraId, out var pin) ? Options.FirstOrDefault(item => item.Key == pin.Key) ?? pin : _automatic;
        set
        {
            if (_disposed || value is null || _cameraId is null) return;
            CancelLoad();
            _manualCapture = null;
            _readError = null;
            if (value is { Key: { } retryKey, Capture.ImageError: not null })
            {
                _loaded.Remove(KeyText(retryKey));
                value = value with { Capture = value.Capture with { ImageError = null } };
                Options = FrameOptions(Options.Select(item => item.Key == retryKey ? value : item));
                if (_live?.Key == retryKey) _live = value;
            }
            if (value.Key is null) _pins.Remove(_cameraId);
            else if (value.Key.CameraId == _cameraId && value.Key.ProjectId == _projectId) _pins[_cameraId] = value;
            else return;
            _selectionRevision++;
            ResolveDisplay();
        }
    }
    public CameraCaptureSelection? InspectionInput => _pendingKey is null ? _inspectionInput : null;
    public CameraFrameScope FrameScope => new(_projectId, _cameraId, _sessionId, _revision, _generation, _scopePath);
    public CameraFrameOption? DisplayedOriginalOption => _pendingKey is null ? _displayed : null;

    public async Task<RunCaptureRecord?> ReadGenerationOriginalAsync(CameraFrameOption option, CancellationToken token)
    {
        var scope = FrameScope;
        if (_disposed || option.Key is not { } key || key.ProjectId != scope.ProjectId || key.CameraId != scope.CameraId
            || Options.FirstOrDefault(item => item.Key == key) is not { Capture: { } capture } current) return null;

        var original = capture.Pixels is not null ? capture : await _readSource(current.ProjectPath, capture with { ImageError = null }, token);
        token.ThrowIfCancellationRequested();
        if (_disposed || scope != FrameScope || !Options.Any(item => item.Key == key && item.ProjectPath == current.ProjectPath)
            || original.ImageError is not null || original.CameraId != key.CameraId || original.AcquisitionId != key.AcquisitionId
            || original.FrameId != key.FrameId || original.ContentSha256 != key.Hash) return null;
        return original;
    }

    public async Task<T?> ProjectArchivedPgmAsync<T>(CameraFrameOption option, Func<Stream, int, int, CancellationToken, T?> project,
        CancellationToken token) where T : class
    {
        var scope = FrameScope;
        if (_disposed || option.Key is not { } key || key.ProjectId != scope.ProjectId || key.CameraId != scope.CameraId
            || Options.FirstOrDefault(item => item.Key == key) is not
                { IsArchived: true, Capture: { Pixels: null, Width: > 0, Height: > 0 } capture } current
            || capture.CameraId != key.CameraId || capture.AcquisitionId != key.AcquisitionId
            || capture.FrameId != key.FrameId || capture.ContentSha256 != key.Hash
            || !string.Equals(Path.GetExtension(capture.SourceRelativePath), ".pgm", StringComparison.OrdinalIgnoreCase)) return null;

        var preview = await RunCaptureSources.ProjectAsync(current.ProjectPath, capture,
            (stream, cancellation) => project(stream, capture.Width!.Value, capture.Height!.Value, cancellation), token);
        token.ThrowIfCancellationRequested();
        return !_disposed && scope == FrameScope && Options.Any(item => item.Key == key && item.ProjectPath == current.ProjectPath)
            ? preview : null;
    }
    public CameraCaptureFrameKey? SelectedFrameKey => SelectedOption.Key;
    ICommand IStudioCaptureFrames.SelectFrame => SelectFrameCommand;
    public RelayCommand SelectFrameCommand => _selectFrameCommand ??= new(value =>
    {
        var option = value as CameraFrameOption ?? Options.FirstOrDefault(item => item.Key == value as CameraCaptureFrameKey);
        if (option is not null) SelectedOption = option;
    }, _ => !_disposed, useCommandManagerRequery: false);
    public RelayCommand PinDisplayedFrameCommand => _pinDisplayedFrameCommand ??= new(_ => PinDisplayedFrame(),
        _ => !_disposed && HasInspectableFrame, useCommandManagerRequery: false);
    public NumericalCameraInput? NumericalInput { get; private set; }
    public ImageSource? Image { get; private set; }
    public bool HasFrame => _displayed?.Capture is not null;
    public bool HasNumericalInput => NumericalInput is not null;
    public bool HasImage => Image is not null || NumericalInput is not null;
    public bool HasInspectableFrame => InspectionInput?.Capture.Pixels is { Length: > 0 } && HasImage;
    public bool HasHeightData => NumericalInput?.Frame.PixelFormat == "HeightMapFloat32LE";
    public bool IsPinned => _cameraId is not null && _pins.ContainsKey(_cameraId);
    public bool IsReference => _displayed is { } item && (IsPinned || item.IsArchived || item.Key != _live?.Key);
    /// <summary>보이는 영상이 완료된 실행의 보관 원본인지(F1: 보관 원본 보기에서는 [실행 입력으로 사용]을 숨긴다).</summary>
    public bool IsDisplayedArchived => _displayed?.IsArchived == true;
    public string OriginText => Origin(_displayed?.Capture?.CaptureOrigin);
    // "출처 · 카메라 이름 · 검사 레시피 이름". 카메라 ID 대신 AcquisitionText와 같은 화면 이름(CameraName)을 쓴다(사용자 지시 2026-12-03).
    public string ContextText => _displayed is { Capture: { } capture }
        ? $"{OriginText} · {CameraName?.Invoke(capture.CameraId) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice")} · {capture.CameraRecipeId ?? "—"}"
            + (ApprovedCameraInputPresentation.ProductSampleText(capture) is { } sample ? "\n" + sample : "")
        : T("Camera.InputNotAcquired");
    // 촬영 ID("camera-b/frame/00000001") 대신 "카메라 이름 · 촬영 N"(ScreenNames, 사용자 지시 2026-12-03). 원래 ID는 AcquisitionIdTip(도움말).
    public string AcquisitionText => _displayed?.Capture is { } capture
        ? $"{CameraName?.Invoke(capture.CameraId) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice")} · {ScreenNames.Capture(capture.AcquisitionId)} · {capture.Width} × {capture.Height} · {capture.PixelFormat ?? "—"}" : "—";
    public string? AcquisitionIdTip => _displayed?.Capture is { } capture ? ScreenNames.IdTip(capture.AcquisitionId) : null;
    /// <summary>카메라 ID → 화면 이름(CameraCommissioningViewModel이 연결).</summary>
    internal Func<string, string>? CameraName { get; set; }
    public string StateText => _pendingKey is not null ? T("Camera.FrameLoading") : _readError ?? (_displayed?.Capture is { } capture
        ? capture.ImageError ?? (capture.Pixels is null ? T("Camera.FrameBytesUnavailable") : !HasImage ? T("Camera.FrameUnsupported") : T("Camera.FrameRecorded"))
        : T("Camera.InputNotAcquired"));
    public string ResultText => _displayed?.Capture?.HeightMapMeasurement?.NotMeasurableReason is not null ? T("Camera.HeightMap.NotMeasurable")
        : RunResultSummaryViewModel.NotMeasurableReason(_displayed?.Capture?.ResultJson, brief: true) is { } notMeasurable ? notMeasurable
        : _displayed?.Capture?.Verdict switch { "OK" => T("Shell.ResultPass"), "NG" => T("Shell.ResultFail"), _ => T("Camera.FrameNoVerdict") };
    public string ResultSourceText => _displayed?.Capture is { } pixelCapture && (pixelCapture.PoseMeasurement is not null || pixelCapture.TextReading is not null)
        ? T("Camera.Pixel.LocalReader") : _displayed?.Capture?.HeightMapMeasurement?.DeviationLimitMillimeters is not null
            ? T("Vision.ApprovedHeight.Source") : EvidenceText("InspectionEvidence", "InspectionId") ?? EvidenceText("ExternalResultEvidence", "TransactionId") ?? T("Camera.FrameNoInspectionEvidence");
    public string ResultMessageText => _displayed?.Capture?.HeightMapMeasurement?.NotMeasurableReason is { } reason
        ? T("Camera.HeightMap.NotMeasurable." + reason)
        : PixelInspectionPresentation.Describe(_displayed?.Capture)
            ?? ApprovedCameraInputPresentation.HeightResultText(_displayed?.Capture)
            ?? RunResultSummaryViewModel.NotMeasurableReason(_displayed?.Capture?.ResultJson) ?? EvidenceText("InspectionEvidence", "Message") ?? string.Empty;
    /// <summary>보이는 촬영의 판정 코드("OK" · "NG"). 판정이 없으면 null.</summary>
    public string? VerdictCode => _displayed?.Capture?.Verdict is "OK" or "NG" ? _displayed.Capture.Verdict : null;
    // 판정 근거는 숫자 사전(JSON)으로 기록된다. 화면에는 읽을 수 있는 이름과 값으로만 보이고, 기록용 번호(seed · 버전 · 표본 수)는 뺀다.
    public string ResultMetricsText => FormatMetrics(EvidenceText("InspectionEvidence", "Metrics"));

    private static readonly HashSet<string> HiddenMetricKeys = new(StringComparer.Ordinal) { "seed", "recipeVersion", "confirmedVersion", "sampleCount" };

    private static string FormatMetrics(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        if (!raw.TrimStart().StartsWith('{')) return raw;
        try
        {
            using var document = JsonDocument.Parse(raw);
            var parts = new List<string>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (HiddenMetricKeys.Contains(property.Name) || property.Value.ValueKind != JsonValueKind.Number) continue;
                double value = property.Value.GetDouble();
                string label = OpenVisionLanguageService.T("Camera.Metric." + property.Name);
                if (label.StartsWith("Camera.Metric.", StringComparison.Ordinal)) label = property.Name;
                string text = property.Name == "coverage" ? (value * 100).ToString("0.#", CultureInfo.CurrentCulture) + " %" : value.ToString("0.##", CultureInfo.CurrentCulture);
                parts.Add($"{label} {text}");
            }
            return string.Join(" · ", parts);
        }
        catch (JsonException) { return raw; }
    }
    public string SceneNote => IsReference ? T("Camera.FrameSceneNote") : string.Empty;
    public string UnitText => _displayed?.Capture?.Unit ?? T("Camera.FrameUnitUnknown");

    internal void RefreshForInspectionReveal(string projectId, string? projectPath, string? cameraId,
        string sessionId, long revision, SimulationSnapshot snapshot, Func<ActiveRunCaptureSnapshot?> getActive,
        Func<IReadOnlyList<MachineRunRecord>> getRecords)
    {
        if (_disposed || _projectId != projectId || snapshot.ProjectId != projectId || _sessionId != sessionId
            || _revision != revision || _generation != snapshot.RuntimeGeneration || cameraId is null || _cameraId != cameraId || IsPinned)
            return;

        var camera = snapshot.Cameras.FirstOrDefault(camera => camera.Id == cameraId);
        if (camera is not { State: VirtualCameraState.FrameReady, CurrentAcquisitionId: { } acquisitionId,
                Result: { FrameEvidence: { } frame } result }
            || result.CameraId != cameraId || result.AcquisitionId != acquisitionId || frame.FrameId != acquisitionId)
            return;
        if (_displayed?.Capture is { } shown && shown.RuntimeGeneration == snapshot.RuntimeGeneration
            && shown.AcquisitionId == acquisitionId && shown.FrameId == frame.FrameId && shown.ContentSha256 == frame.ContentSha256)
            return;

        var active = getActive();
        var records = getRecords();
        // Resolve the newly completed acquisition on reveal. If its payload must load,
        // use the existing pending frame state without showing the previous live result.
        _displayed = null;
        Refresh(projectId, projectPath, cameraId, sessionId, revision, snapshot, active, records);
    }

    internal void Refresh(string projectId, string? projectPath, string? cameraId, string sessionId, long revision,
        SimulationSnapshot snapshot, ActiveRunCaptureSnapshot? active, IReadOnlyList<MachineRunRecord> records)
    {
        if (_disposed) return;
        if (_projectId != projectId || _sessionId != sessionId)
        {
            CancelLoad();
            _pins.Clear(); _loaded.Clear(); _activeOptions.Clear(); _lastFrames.Clear(); _renderedKey = null;
            _displayed = null; _live = null; _liveSource = null; _pendingKey = null; _readError = null;
            _manualCapture = null;
            _activeRunId = null;
            _selectionRevision++;
        }
        else if (_generation != snapshot.RuntimeGeneration)
        {
            CancelLoad();
            foreach (var id in _pins.Where(pair => !pair.Value.IsArchived && pair.Value.Key?.ScopeId.StartsWith("runtime:", StringComparison.Ordinal) == true).Select(pair => pair.Key).ToArray()) _pins.Remove(id);
            _loaded.Clear(); _activeOptions.Clear(); _lastFrames.Clear(); _renderedKey = null;
            _displayed = null; _live = null; _liveSource = null; _pendingKey = null; _readError = null;
            _manualCapture = null;
            _selectionRevision++;
        }
        // R5L2: 새 실행이 시작되면(활성 실행 ID가 바뀌면) 보관 고정까지 모든 카메라의 고정을 풀어 "최신 이미지 자동 표시"로 돌아간다.
        // 고정(pin)만 풀고 보관된 영상 목록 항목은 지우지 않는다. 같은 실행이 끝난 뒤에는 ID가 그대로라 다시 풀지 않는다.
        if (active?.ProjectId == projectId && active.RunId != _activeRunId)
        {
            _activeRunId = active.RunId;
            if (_pins.Count > 0)
            {
                CancelLoad();
                _pins.Clear();
                _manualCapture = null;
                _readError = null;
                _selectionRevision++;
            }
        }
        if (_cameraId != cameraId || _revision != revision || !string.Equals(_scopePath, projectPath, StringComparison.OrdinalIgnoreCase))
        {
            CancelLoad();
            _manualCapture = null;
            _selectionRevision++;
            if (!string.Equals(_scopePath, projectPath, StringComparison.OrdinalIgnoreCase)) _loaded.Clear();
        }
        _scopePath = projectPath;
        _projectId = projectId; _cameraId = cameraId; _sessionId = sessionId; _revision = revision; _generation = snapshot.RuntimeGeneration;
        _automatic = new(T("Camera.FrameLatest"));
        var options = new List<CameraFrameOption>();
        if (active?.ProjectId == projectId && active.RuntimeGeneration == snapshot.RuntimeGeneration)
            foreach (var capture in active.Captures.Where(item => item.Metadata.CameraId == cameraId).OrderByDescending(item => item.Metadata.Tick))
            {
                if (!_activeOptions.TryGetValue(capture, out var option))
                    _activeOptions[capture] = option = Option(projectId, active.RunId, capture.ToRecord(), projectPath);
                options.Add(Option(projectId, active.RunId, option.Capture!, projectPath));
            }
        var currentEntries = active?.Captures.ToHashSet() ?? [];
        foreach (var obsolete in _activeOptions.Keys.Where(item => !currentEntries.Contains(item)).ToArray()) _activeOptions.Remove(obsolete);
        foreach (var record in records.Where(item => item.RecipeId == projectId))
            foreach (var capture in record.Captures.Where(item => item.CameraId == cameraId).OrderByDescending(item => item.Tick))
            {
                var item = Option(projectId, record.Id, capture, record.ProjectPath, archived: true);
                if (options.All(existing => existing.Key != item.Key)) options.Add(item);
            }
        var camera = snapshot.ProjectId == projectId ? snapshot.Cameras.FirstOrDefault(item => item.Id == cameraId) : null;
        if (_manualCapture is { } pending && (camera?.CurrentAcquisitionId != pending.AcquisitionId || camera.State == VirtualCameraState.Faulted)) _manualCapture = null;
        _live = CreateLive(projectId, projectPath, snapshot, active, camera);
        if (_live is { Capture.Pixels: not null } accepted && cameraId is not null) _lastFrames[cameraId] = accepted;
        if (_live is { } live && options.All(item => item.Key != live.Key)) options.Insert(0, live);
        else if (_live is null && cameraId is not null && _lastFrames.TryGetValue(cameraId, out var previous) && options.All(item => item.Key != previous.Key)) options.Insert(0, previous);
        if (cameraId is not null && _pins.TryGetValue(cameraId, out var pinned))
        {
            int index = options.FindIndex(item => item.Key == pinned.Key);
            if (index < 0) options.Add(pinned);
            else if (pinned.IsFrozenOriginal)
            {
                var current = options[index];
                options[index] = _pins[cameraId] = pinned with { IsArchived = pinned.IsArchived || current.IsArchived, Label = current.Label };
            }
            else _pins[cameraId] = options[index];
        }
        // 실행 중에는 스냅샷마다 이 갱신이 불린다. 내용이 같으면 같은 목록을 유지해 콤보 상자 항목 · 바인딩을 매번 새로 만들지 않는다
        // (2026-12-04 전체 실행 멈춤 진단: 스냅샷마다 생긴 바인딩 정리 작업이 쌓여 UI 스레드가 한가해지지 못함).
        options.Insert(0, _automatic);
        if (!options.SequenceEqual(Options)) Options = FrameOptions(options);
        ResolveDisplay();
    }

    /// <summary>카메라의 보관 고정을 풀어 그 카메라의 마지막 촬영(최신 이미지 자동 표시)으로 돌아간다. 현재 보는 카메라가 아니면 다음 갱신 때 반영된다.</summary>
    internal void ShowLatest(string cameraId)
    {
        if (_disposed || !_pins.Remove(cameraId) || _cameraId != cameraId) return;
        CancelLoad();
        _manualCapture = null;
        _readError = null;
        _selectionRevision++;
        ResolveDisplay();
    }

    private void PinDisplayedFrame()
    {
        var source = InspectionInput;
        var displayed = _displayed;
        if (_disposed || source is not { IsPayloadValidated: true, Capture: { ImageError: null, Pixels: { Length: > 0 } pixels } }
            || displayed is not { Key: { } key } || key != source.Key || key.CameraId != _cameraId || key.ProjectId != _projectId
            || source.SessionId != _sessionId || source.DocumentRevision != _revision || source.RuntimeGeneration != _generation
            || source.SelectionRevision != _selectionRevision) return;

        var ownedPixels = pixels.ToArray();
        var capture = source.Capture with { Pixels = ownedPixels, PreviewGray8 = source.Capture.PreviewGray8?.ToArray() };
        if (capture.FrameId is not { Length: > 0 } || string.IsNullOrWhiteSpace(capture.AcquisitionId) ||
            capture.ContentLength is { } length && length != ownedPixels.LongLength ||
            !string.Equals(key.Hash, Convert.ToHexString(SHA256.HashData(ownedPixels)), StringComparison.OrdinalIgnoreCase))
        {
            ReportPinError("Camera.FrameBytesUnavailable");
            return;
        }

        var numerical = CameraGenerationConditionAssets.RestoreNumericalInput(capture);
        if (capture.PixelFormat == "HeightMapFloat32LE")
        {
            if (numerical is null)
            {
                ReportPinError("Camera.FrameUnsupported");
                return;
            }
            if (capture.HeightMapMeasurement is null)
            {
                // A live legacy frame may still own its acquisition pitch even when the saved record does not.
                numerical = NumericalInput is { Frame.PixelFormat: "HeightMapFloat32LE" } original &&
                    original.Frame.ContentSha256 == numerical.Frame.ContentSha256 ? original : null;
            }
            if (numerical is null || !double.IsFinite(numerical.MillimetersPerPixelX) || numerical.MillimetersPerPixelX <= 0 ||
                !double.IsFinite(numerical.MillimetersPerPixelY) || numerical.MillimetersPerPixelY <= 0)
            {
                ReportPinError("Camera.FramePinPitchUnavailable");
                return;
            }
        }
        else if (numerical is null && !CanDecodeOriginalImage(capture))
        {
            ReportPinError("Camera.FrameUnsupported");
            return;
        }

        if (_disposed || !ReferenceEquals(_inspectionInput, source) || _pendingKey is not null) return;
        var pinned = displayed with { Capture = capture, NumericalInput = numerical, IsFrozenOriginal = true };
        Options = FrameOptions(Options.Any(item => item.Key == pinned.Key)
            ? Options.Select(item => item.Key == pinned.Key ? pinned : item)
            : Options.Append(pinned));
        SelectedOption = pinned;
    }

    private void ReportPinError(string key)
    {
        _readError = T(key);
        OnPropertyChanged(nameof(StateText));
        if (_notifiedDisplayValues is { } notified) notified[Array.IndexOf(DisplayPropertyNames, nameof(StateText))] = StateText;
    }

    // 실행 중에는 스냅샷마다(카메라 투영 갱신 두 곳) ResolveDisplay가 불린다. 예전에는 빈 이름으로 알려 이 뷰모델에 걸린 바인딩이 모두 다시 읽혔고,
    // 영상 목록 상자의 SelectedValue가 매번 강제로 다시 평가되며 항목마다 바인딩을 새로 걸었다(WPF 정리 작업 예약, 2026-12-06 측정).
    // 이제 공개 속성 값을 마지막으로 알린 값과 비교해 바뀐 이름만 알린다. 처음 한 번은 빈 이름으로 알린다(예전과 같음).
    // 공개 속성을 새로 만들면 DisplayPropertyNames와 ReadDisplayValues에 같은 순서로 넣는다(명령 속성은 처음 만든 객체를 계속 쓰므로 넣지 않는다).
    private static readonly string[] DisplayPropertyNames =
    [
        nameof(Options), nameof(SelectedOption), nameof(InspectionInput), nameof(SelectedFrameKey), nameof(NumericalInput), nameof(Image),
        nameof(HasFrame), nameof(HasNumericalInput), nameof(HasImage), nameof(HasInspectableFrame), nameof(HasHeightData), nameof(IsPinned), nameof(IsReference),
        nameof(IsDisplayedArchived), nameof(OriginText), nameof(ContextText), nameof(AcquisitionText), nameof(AcquisitionIdTip), nameof(StateText),
        nameof(ResultText), nameof(ResultSourceText), nameof(ResultMessageText), nameof(VerdictCode), nameof(ResultMetricsText), nameof(SceneNote), nameof(UnitText),
    ];
    private object?[]? _notifiedDisplayValues;

    private object?[] ReadDisplayValues() =>
    [
        Options, SelectedOption, InspectionInput, SelectedFrameKey, NumericalInput, Image,
        HasFrame, HasNumericalInput, HasImage, HasInspectableFrame, HasHeightData, IsPinned, IsReference,
        IsDisplayedArchived, OriginText, ContextText, AcquisitionText, AcquisitionIdTip, StateText,
        ResultText, ResultSourceText, ResultMessageText, VerdictCode, ResultMetricsText, SceneNote, UnitText,
    ];

    private void RaiseChangedDisplayProperties()
    {
        var values = ReadDisplayValues();
        var notified = _notifiedDisplayValues;
        _notifiedDisplayValues = values;
        if (notified is null)
        {
            OnPropertyChanged(string.Empty);
            return;
        }
        for (int index = 0; index < values.Length; index++)
        {
            if (!Equals(notified[index], values[index])) OnPropertyChanged(DisplayPropertyNames[index]);
        }
    }

    private static bool CanDecodeOriginalImage(RunCaptureRecord capture)
    {
        if (RunCaptureDisplay.Create(capture with { PreviewGray8 = null }).Image is not BitmapSource image
            || image.PixelWidth != capture.Width || image.PixelHeight != capture.Height || capture.PixelFormat is not { Length: > 0 } format)
            return false;
        return format switch
        {
            "Mono8" or "Gray8" or "BayerRG8" => image.Format.BitsPerPixel == 8,
            "RGB8" or "Rgb24" or "Bgr24" => image.Format.BitsPerPixel == 24,
            "Rgba32" or "Bgra32" => image.Format.BitsPerPixel == 32,
            "GrayAlpha16" => image.Format.BitsPerPixel is 16 or 32,
            _ => string.Equals(format, image.Format.ToString(), StringComparison.OrdinalIgnoreCase)
        };
    }

    internal void ShowLatest()
    {
        _manualCapture = null;
        _readError = null;
        if (_cameraId is not null) _pins.Remove(_cameraId);
        CancelLoad();
        _selectionRevision++;
        ResolveDisplay();
    }

    internal void RefreshLocalization()
    {
        if (_disposed) return;
        _automatic = new(T("Camera.FrameLatest"));
        CameraFrameOption Relabel(CameraFrameOption item) => item.Capture is { } capture ? item with { Label = Label(capture, item.Key!.ScopeId, item.IsArchived), IdTip = IdTip(capture, item.Key!.ScopeId) } : _automatic;
        Options = FrameOptions(Options.Select(Relabel));
        foreach (var id in _pins.Keys.ToArray()) _pins[id] = Relabel(_pins[id]);
        foreach (var id in _lastFrames.Keys.ToArray()) _lastFrames[id] = Relabel(_lastFrames[id]);
        if (_displayed is not null) _displayed = Relabel(_displayed);
        if (_live is not null) _live = Relabel(_live);
        OnPropertyChanged(string.Empty);
        _notifiedDisplayValues = ReadDisplayValues();
    }

    internal void FollowAcceptedCapture(string projectId, string sessionId, long revision, long generation, VirtualCameraSnapshot camera)
    {
        if (_disposed || _projectId != projectId || _sessionId != sessionId || _revision != revision || _generation != generation
            || _cameraId != camera.Id || camera.CurrentAcquisitionId is null || camera.State == VirtualCameraState.Faulted
            || _pins.GetValueOrDefault(camera.Id)?.IsFrozenOriginal == true) return;
        _manualCapture = (camera.Id, camera.CurrentAcquisitionId);
        ResolveDisplay();
    }

    private CameraFrameOption Option(string projectId, string scope, RunCaptureRecord capture, string? path, bool archived = false, NumericalCameraInput? numerical = null)
    {
        var key = new CameraCaptureFrameKey(projectId, scope, capture.CameraId, capture.AcquisitionId, capture.FrameId, capture.ContentSha256);
        // 읽은 픽셀은 해시로 식별되므로 원본 경로와 관계없이 다시 쓴다. 읽기 오류는 그 경로를 읽은 결과라서,
        // 같은 프레임이 다른 원본 경로를 가리키면(예: 없는 파일 → 있는 파일) 이전 오류를 쓰지 않고 다시 읽는다.
        if (_loaded.TryGetValue(KeyText(key), out var loaded)
            && (loaded.ImageError is null || string.Equals(loaded.SourceRelativePath, capture.SourceRelativePath, StringComparison.Ordinal))) capture = capture with { Pixels = loaded.Pixels, PreviewGray8 = loaded.PreviewGray8 ?? capture.PreviewGray8, ImageError = loaded.ImageError };
        return new(Label(capture, scope, archived), key, capture, path, archived, numerical) { IdTip = IdTip(capture, scope) };
    }

    private CameraFrameOption? CreateLive(string projectId, string? path, SimulationSnapshot snapshot, ActiveRunCaptureSnapshot? active, VirtualCameraSnapshot? camera)
    {
        if (camera is not { CurrentAcquisitionId: { } id }) return null;
        var input = camera.Result?.NumericalInput ?? camera.NumericalInput;
        var height = input?.HeightMapMeasurement;
        bool notMeasurable = camera.State == VirtualCameraState.Faulted && (height?.NotMeasurableReason is not null || input?.ImageNotMeasurableReason is not null);
        if (!notMeasurable && camera.State is not (VirtualCameraState.FrameReady or VirtualCameraState.AwaitingExternalResult)) return null;
        var frame = camera.Result?.FrameEvidence ?? camera.FrameEvidence ?? input?.Frame;
        if (frame is null || frame.FrameId != id || camera.Result is { } result && result.AcquisitionId != id) return null;
        var known = _lastFrames.GetValueOrDefault(camera.Id);
        bool knownRun = known?.Key is { } knownKey && !knownKey.ScopeId.StartsWith("runtime:", StringComparison.Ordinal)
            && known.Capture?.RuntimeGeneration == snapshot.RuntimeGeneration && knownKey.AcquisitionId == id && knownKey.FrameId == frame.FrameId && knownKey.Hash == frame.ContentSha256;
        string scope = active?.ProjectId == projectId && active.RuntimeGeneration == snapshot.RuntimeGeneration
            && active.Captures.Any(item => item.Metadata.CameraId == camera.Id && item.Metadata.AcquisitionId == id) ? active.RunId
            : knownRun ? known!.Key!.ScopeId : "runtime:" + _sessionId + ":" + snapshot.RuntimeGeneration;
        if (_live?.Key == new CameraCaptureFrameKey(projectId, scope, camera.Id, id, frame.FrameId, frame.ContentSha256) && _liveSource == camera)
            return Option(projectId, scope, _live.Capture!, path, numerical: input);
        _liveSource = camera;
        var captureInput = camera.Result?.CaptureInput ?? camera.CaptureInput;
        bool captureOnlyRaster = frame.RawRaster is not null && height is null;
        var capture = new RunCaptureRecord
        {
            AcquisitionId = id, CameraId = camera.Id, CameraRecipeId = camera.CurrentRecipeId, FrameId = frame.FrameId,
            ContentSha256 = frame.ContentSha256, ContentLength = frame.ContentLength, SourceRelativePath = frame.SourceRelativePath,
            Width = frame.Width, Height = frame.Height, PixelFormat = frame.PixelFormat, Pixels = input?.CopyInspectionBytes(),
            PreviewGray8 = input?.CopyPreview(), RawRaster = frame.RawRaster, ProductSample = frame.ProductSample,
            RuntimeGeneration = snapshot.RuntimeGeneration, AcquisitionOrdinal = camera.AcquisitionOrdinal,
            CaptureOrigin = captureInput?.Mode.ToString(), CaptureContextJson = captureInput is null ? null : JsonSerializer.Serialize(captureInput),
            Verdict = captureOnlyRaster || camera.Result is null ? null : camera.Result.Decision == OpenVisionLab.Machine.Core.Devices.PlaceholderInspectionDecision.Pass ? "OK" : "NG",
            ResultJson = captureOnlyRaster ? null : input?.ImageNotMeasurableReason is { } reason
                ? JsonSerializer.Serialize(new { NotMeasurable = new { Reason = reason, input.MeasurablePixels, input.RequiredPixels, input.ProductCoverage } })
                : camera.Result is null ? null : JsonSerializer.Serialize(new { camera.Result.InspectionEvidence, camera.Result.ExternalResultEvidence, camera.Result.Decision }),
            Tick = snapshot.TickIndex, Unit = height?.DeviationLimitMillimeters is not null ? "mm"
                : frame.RawRaster is null && input?.Frame.PixelFormat == "HeightMapFloat32LE" ? "LU" : null,
            HeightMapMeasurement = height, ProductId = camera.Result?.WorkpieceInstanceId ?? (notMeasurable ? camera.WorkpieceId : null),
            PoseMeasurement = camera.Result?.PoseMeasurement, TextReading = camera.Result?.TextReading,
            PixelInspectionCompletion = camera.PixelInspection is null ? null : OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionCompletion.Completed,
            ExpectedMarkText = camera.PixelInspection?.Kind == OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionKind.Text ? camera.PixelInspection.ExpectedText : null
        };
        return Option(projectId, scope, capture, path, numerical: input);
    }

    private void ResolveDisplay()
    {
        var previousInspection = InspectionInput;
        var desired = IsPinned ? SelectedOption : _live ?? (_cameraId is not null ? _lastFrames.GetValueOrDefault(_cameraId) : null) ?? Options.FirstOrDefault(item => item.Key is not null);
        bool followManual = _manualCapture is { } pending && _live?.Key is { } liveKey && liveKey.CameraId == pending.CameraId && liveKey.AcquisitionId == pending.AcquisitionId;
        if (followManual) desired = _live;
        var selected = desired;
        _pendingKey = null;
        if (desired is { Key: { } desiredKey, Capture.Pixels: null, NumericalInput: null })
        {
            bool keepPrevious = _displayed is { Capture.Pixels: not null, Key: { } previousKey }
                && previousKey.ProjectId == desiredKey.ProjectId && previousKey.CameraId == desiredKey.CameraId;
            if (keepPrevious) selected = _displayed;
            _readError = desired.Capture.ImageError ?? (desired.Capture.SourceRelativePath is null ? T("Camera.FrameBytesUnavailable") : null);
            if (_readError is null) _pendingKey = desiredKey;
            else if (keepPrevious && IsPinned && _cameraId is not null) _pins[_cameraId] = _displayed!;
        }
        else if (_displayed?.Key != selected?.Key) _readError = null;
        if (_displayed?.Key != selected?.Key) _selectionRevision++;
        _displayed = selected;
        var capture = selected?.Capture;
        if (selected is null || _renderedKey != selected.Key || Image is null && NumericalInput is null)
        {
            _renderedKey = selected?.Key;
            Image = capture is null ? null : RunCaptureDisplay.Create(capture).Image;
            if (Image is System.Windows.Media.Imaging.BitmapSource bitmap && (bitmap.PixelWidth != capture?.Width || bitmap.PixelHeight != capture?.Height)) Image = null;
            NumericalInput = selected?.NumericalInput ?? (capture is not null ? CameraGenerationConditionAssets.RestoreNumericalInput(capture) : null);
        }
        if (followManual && _pendingKey is null)
        {
            if (_readError is null && HasImage && capture?.Pixels is not null && _cameraId is not null)
            {
                _pins[_cameraId] = selected!;
                _selectionRevision++;
            }
            _manualCapture = null;
        }
        _inspectionInput = selected?.Key is { } key && capture is not null
            ? new(key, capture, selected.ProjectPath, _sessionId, _revision, _generation, _selectionRevision, IsReference, HasImage) : null;
        RaiseChangedDisplayProperties();
        _pinDisplayedFrameCommand?.RaiseCanExecuteChanged();
        if (previousInspection?.Key != InspectionInput?.Key || previousInspection?.SelectionRevision != InspectionInput?.SelectionRevision
            || previousInspection?.IsReference != InspectionInput?.IsReference || (previousInspection?.Capture.Pixels is null) != (InspectionInput?.Capture.Pixels is null))
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        var retained = _pins.Values.Select(item => item.Key).Append(_displayed?.Key).Append(_live?.Key).Where(key => key is not null).Select(key => KeyText(key!)).ToHashSet(StringComparer.Ordinal);
        foreach (var obsolete in _loaded.Keys.Where(key => !retained.Contains(key)).ToArray()) _loaded.Remove(obsolete);
        if (desired is { Key: { } sourceKey, Capture: { Pixels: null, ImageError: null, SourceRelativePath: not null } source } && _loadingKey != sourceKey)
            _ = LoadSourceAsync(desired, source);
    }

    private async Task LoadSourceAsync(CameraFrameOption selected, RunCaptureRecord capture)
    {
        CancelLoad();
        var request = new CancellationTokenSource();
        _loading = request;
        var token = request.Token;
        var key = selected.Key!;
        var session = _sessionId;
        long revision = _revision, generation = _generation, selectionRevision = _selectionRevision;
        _loadingKey = key;
        try
        {
            var loaded = await _readSource(selected.ProjectPath, capture, token);
            if (loaded.ImageError is { } readError && capture.SourceRelativePath is { } relative)
                loaded = loaded with { ImageError = DescribeSourceReadError(selected.ProjectPath, relative, readError) };
            if (token.IsCancellationRequested || _disposed || _pendingKey != key || _sessionId != session || _revision != revision
                || _generation != generation || _selectionRevision != selectionRevision
                || !Options.Any(item => item.Key == key && string.Equals(item.ProjectPath, selected.ProjectPath, StringComparison.OrdinalIgnoreCase))) return;
            if (Options.FirstOrDefault(item => item.Key == key)?.Capture is { } current) loaded = current with { Pixels = loaded.Pixels, PreviewGray8 = loaded.PreviewGray8 ?? current.PreviewGray8, ImageError = loaded.ImageError };
            _loaded[KeyText(key)] = loaded;
            var updated = selected with { Capture = loaded };
            Options = FrameOptions(Options.Select(item => item.Key == key ? updated : item));
            if (_cameraId is { } camera && _pins.GetValueOrDefault(camera)?.Key == key) _pins[camera] = updated;
            if (_live?.Key == key) _live = updated;
            if (_cameraId is not null && _lastFrames.GetValueOrDefault(_cameraId)?.Key == key) _lastFrames[_cameraId] = updated;
            _renderedKey = null;
            _loadingKey = null;
            ResolveDisplay();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_loading, request)) { _loading = null; _loadingKey = null; }
            request.Dispose();
        }
    }

    private void CancelLoad()
    {
        _loading?.Cancel();
        _loading = null;
        _loadingKey = null;
    }

    private string? EvidenceText(string section, string property)
    {
        if (_displayed?.Capture?.ResultJson is not { } json) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(section, out var evidence) && evidence.ValueKind == JsonValueKind.Object && evidence.TryGetProperty(property, out var value)
                ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText() : null;
        }
        catch (JsonException) { return null; }
    }

    // 선택 상자 글: "실행 #2 · 현재 장면 촬영 · 촬영 3"(보관 실행은 "보관 실행 #N"). 실행 ID(GUID) · 촬영 ID · 프레임 ID는 글에 넣지 않는다(사용자 지시 2026-12-03).
    // 실행 번호를 모르면 "실행"만 보이고, 원래 키는 IdTip(선택 상자 도움말)에만 둔다.
    private string Label(RunCaptureRecord capture, string scope, bool archived)
    {
        string run = string.Empty;
        if (!scope.StartsWith("runtime:", StringComparison.Ordinal))
        {
            int? runNo = RunNumber?.Invoke(scope);
            run = (archived && runNo is { } archivedNo ? string.Format(CultureInfo.CurrentCulture, T("Camera.FrameArchivedRunFormat"), archivedNo) : ScreenNames.Run(runNo)) + " · ";
        }
        string origin = capture.CaptureOrigin is "Scene" or "Sample" ? T("Camera.Capture" + capture.CaptureOrigin) : Origin(capture.CaptureOrigin);
        string shot = capture.AcquisitionOrdinal is { } number
            ? string.Format(CultureInfo.CurrentCulture, T("ScreenName.Capture"), number)
            : ScreenNames.Capture(capture.AcquisitionId);
        return $"{run}{origin} · {shot}";
    }

    // 선택 상자 도움말의 원래 키: 실행 ID(실행 중 임시 범위 runtime:…는 빼고) · 촬영 ID · 촬영 ID와 다른 프레임 ID.
    private static string? IdTip(RunCaptureRecord capture, string scope)
    {
        var ids = new List<string>();
        if (!scope.StartsWith("runtime:", StringComparison.Ordinal) && scope.Length > 0) ids.Add(scope);
        if (!string.IsNullOrEmpty(capture.AcquisitionId)) ids.Add(capture.AcquisitionId);
        if (!string.IsNullOrEmpty(capture.FrameId) && capture.FrameId != capture.AcquisitionId) ids.Add(capture.FrameId);
        return ids.Count == 0 ? null : ScreenNames.IdTip(string.Join(" · ", ids));
    }
    private static string Origin(string? origin) => T(origin switch { "Scene" => "Camera.CaptureOriginScene", "Sample" => "Camera.CaptureOriginSample", "Configured" => "Camera.CaptureOriginConfigured", _ => "Camera.FrameOriginUnknown" });
    private static string T(string key) => OpenVisionLanguageService.T(key);
    private static string KeyText(CameraCaptureFrameKey key) => JsonSerializer.Serialize(key);

    // WPF가 비알림 목록의 뷰를 임시 보관하면서 지나간 프레임까지 붙잡지 않도록 한다.
    private static ReadOnlyObservableCollection<CameraFrameOption> FrameOptions(IEnumerable<CameraFrameOption> items) =>
        new(new ObservableCollection<CameraFrameOption>(items));

    public void Dispose()
    {
        _disposed = true; CancelLoad(); _pins.Clear(); _loaded.Clear(); _activeOptions.Clear(); _lastFrames.Clear();
        Options = ReadOnlyObservableCollection<CameraFrameOption>.Empty;
        _displayed = null; _live = null; _inspectionInput = null; Image = null; NumericalInput = null;
        _pinDisplayedFrameCommand?.RaiseCanExecuteChanged();
    }
}
