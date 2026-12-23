using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Vision.Contracts;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안 historyRetry "선택 이미지 재검사" · reinspectDlg · manualRequest: 장비를 움직이지 않고 보관된 촬영 한 장을 내장 판정으로 다시 판정한다.
/// 결과는 이 세션의 "이 이미지의 수동 재검사" 목록에만 남는다. 원 실행의 판정 · 배출 · 저장된 기록은 바꾸지 않는다.
/// 판정 기준은 지금 레시피의 그 카메라 값(NG 면적 기준 · 2D ROI)이고, 카메라가 없으면 기본 기준(2 mm², ROI 없음)을 쓴다.
/// 외부 Studio 검사는 연동 규격상 Studio에서 실행해야 결과가 돌아오므로 여기서는 요청하지 않는다.
/// </summary>
public sealed partial class RunAnalysisViewModel
{
    private RunCaptureRecord? _reinspectTarget;
    private RelayCommand? _openReinspectCommand;
    private RelayCommand? _closeReinspectCommand;
    private RelayCommand? _requestReinspectCommand;
    private int _reinspectSequence;
    private AsyncRelayCommand? _batchCommand;
    private string _batchSummary = string.Empty;
    private RunCaptureRecord? _firstChanged;
    private RelayCommand? _openChanged;
    public bool CanShowChangedCapture => _firstChanged is not null && !ReferenceEquals(_firstChanged, SelectedCapture);
    public RelayCommand OpenChangedCaptureCommand => _openChanged ??= new RelayCommand(_ =>
    {
        if (!IsBusy && _firstChanged is { } changed && Selected?.Record.Captures.Any(frame => ReferenceEquals(frame, changed)) == true)
            SelectedCapture = changed;
    }, _ => !IsBusy && CanShowChangedCapture);
    public string BatchReinspectSummary { get => _batchSummary; private set => SetProperty(ref _batchSummary, value); }

    private VirtualCameraDefinition? CurrentBatchCamera =>
        _reinspectTarget is { } target && Selected?.Record.RecipeId == _project().Id &&
        _project().Devices.Where(device => device.Id == target.CameraId).Take(2).ToArray() is [var device]
            ? device.Camera : null;

    private RunCaptureRecord[] BatchCaptures() =>
        _reinspectTarget is { } target && Selected is { } entry
            ? entry.Record.Captures.Where(frame => frame.CameraId == target.CameraId).ToArray() : [];

    public string ReinspectRuleText => string.Format(CultureInfo.CurrentCulture,
        T(CurrentBatchCamera?.ImageJudgment?.Roi2D is null ? "RunHistory.Reinspect.Whole" : "RunHistory.Reinspect.Region"),
        RunCaptureReinspection.AreaLimit(CurrentBatchCamera));

    public bool ShowBatchReinspect => CurrentBatchCamera is not null && BatchCaptures().Length > 1;
    public string BatchReinspectLabel => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Reinspect.Batch"), BatchCaptures().Length);
    public AsyncRelayCommand BatchReinspectCommand => _batchCommand ??= new AsyncRelayCommand(
        _ => ReinspectBatchAsync(), _ => ShowBatchReinspect && CanOpenReinspect(), ReportError);

    internal async Task ReinspectBatchAsync()
    {
        if (!CanOpenReinspect() || Selected is not { } entry || _reinspectTarget is not { } target ||
            !ReferenceEquals(target, SelectedCapture) || CurrentBatchCamera is not { } camera) return;
        var frames = BatchCaptures();
        if (frames.Length < 2) return;
        var ids = entry.Record.Captures.ToLookup(frame => frame.AcquisitionId);
        var rule = System.Text.Json.JsonSerializer.Serialize(camera);
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<VirtualCameraDefinition>(rule)!;
        IsBusy = true;
        try
        {
            var judged = await Task.Run(() => frames.Select(frame =>
                string.IsNullOrWhiteSpace(frame.AcquisitionId) || ids[frame.AcquisitionId].Count() != 1 ||
                frame.ImageError is not null || frame.PixelFormat == "HeightMapFloat32LE" || frame.Pixels is not { Length: > 0 }
                    ? null : RunCaptureReinspection.Judge(frame, snapshot)).ToArray());
            if (_disposed || !ReferenceEquals(Selected, entry) || !ReferenceEquals(_reinspectTarget, target)) return;
            if (!ReferenceEquals(target, SelectedCapture) || !_canApply() || CurrentBatchCamera is not { } current ||
                System.Text.Json.JsonSerializer.Serialize(current) != rule)
            {
                StatusText = T("RunHistory.Reinspect.BatchChanged");
                CloseReinspectCard();
                return;
            }
            int ok = 0, ng = 0, changed = 0;
            _firstChanged = null;
            for (int i = 0; i < frames.Length; i++)
            {
                if (judged[i] is not { } judgment) continue;
                var frame = frames[i];
                var item = SaveReinspection(entry.Record.Id, frame, judgment);
                if (item.IsPass) ok++;
                if (item.IsNg) ng++;
                if (frame.Verdict == "OK" && item.IsNg || frame.Verdict == "NG" && item.IsPass)
                {
                    _firstChanged ??= frame;
                    changed++;
                }
            }
            BatchReinspectSummary = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Reinspect.BatchResult"),
                CaptureCamera(target), frames.Length, ok, ng, changed, frames.Length - ok - ng);
            StatusText = BatchReinspectSummary;
            CloseReinspectCard();
        }
        finally { IsBusy = false; }
    }

    /// <summary>이 세션에서 만든 수동 재검사 결과(모든 실행). 저장하지 않는다.</summary>
    private readonly List<RunReinspectResult> _reinspections = [];

    public bool IsReinspectOpen => _reinspectTarget is not null;

    public string ReinspectImageText => _reinspectTarget is { } capture
        ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Reinspect.Image"), CaptureLabel(capture)) : string.Empty;

    /// <summary>[다시 시험·비교…] 카드의 "선택 이미지 재검사" 설명. 고른 이미지는 촬영 ID 대신 "카메라 이름 · 촬영 N", 없으면 일반 문구.</summary>
    public string RetryInspectHint => OpenVisionLab.Localization.KoreanJosa.Resolve(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Retry.InspectHint"),
        SelectedCapture is { AcquisitionId.Length: > 0 } capture ? CaptureCamera(capture) + " · " + ScreenNames.Capture(capture.AcquisitionId) : T("RunHistory.Retry.InspectSelected")));

    /// <summary>선택 이미지를 다시 판정할 수 없는 이유와 고칠 방법. 할 수 있으면 빈 문자열.</summary>
    public string ReinspectUnavailableText => SelectedCapture is { } capture ? ReinspectBlockReason(capture) ?? string.Empty : string.Empty;

    public IReadOnlyList<RunReinspectResult> SelectedCaptureReinspections => Selected is { } entry && SelectedCapture is { } capture
        ? _reinspections.Where(item => item.RunId == entry.Record.Id && item.AcquisitionId == capture.AcquisitionId).Reverse().ToArray()
        : [];

    public bool HasSelectedCaptureReinspections => SelectedCaptureReinspections.Count > 0;

    public RelayCommand OpenReinspectCommand => _openReinspectCommand ??= new(_ =>
    {
        if (!CanOpenReinspect()) return;
        IsRetryChoiceOpen = false;
        _reinspectTarget = SelectedCapture;
        NotifyReinspect();
    }, _ => CanOpenReinspect());

    public RelayCommand CloseReinspectCommand => _closeReinspectCommand ??= new(_ => CloseReinspectCard());

    public RelayCommand RequestReinspectCommand => _requestReinspectCommand ??= new(_ => RequestReinspect(), _ => _reinspectTarget is not null && !IsBusy);

    private bool CanOpenReinspect() => !_disposed && !IsBusy && _canApply() && Selected is { } entry && SelectedCapture is { } capture
        && entry.Record.Captures.Any(item => ReferenceEquals(item, capture)) && ReinspectBlockReason(capture) is null;

    private void CloseReinspectCard()
    {
        if (_reinspectTarget is null) return;
        _reinspectTarget = null;
        NotifyReinspect();
    }

    private void NotifyReinspect()
    {
        foreach (var name in new[] { nameof(IsReinspectOpen), nameof(ReinspectImageText), nameof(SelectedCaptureReinspections), nameof(HasSelectedCaptureReinspections) })
            OnPropertyChanged(name);
        OnPropertyChanged(nameof(CanShowChangedCapture));
        OnPropertyChanged(nameof(ReinspectRuleText));
        OnPropertyChanged(nameof(BatchReinspectLabel));
        OnPropertyChanged(nameof(ShowBatchReinspect));
        _batchCommand?.RaiseCanExecuteChanged();
        RequestReinspectCommand.RaiseCanExecuteChanged();
    }

    /// <summary>선택 촬영이 바뀌면 재검사 설명 · 목록을 다시 알린다(SelectedCapture setter에서 부른다).</summary>
    private void NotifySelectedCaptureReinspect()
    {
        BatchReinspectSummary = string.Empty;
        _firstChanged = null;
        OnPropertyChanged(nameof(CanShowChangedCapture));
        foreach (var name in new[] { nameof(RetryInspectHint), nameof(ReinspectUnavailableText), nameof(SelectedCaptureReinspections), nameof(HasSelectedCaptureReinspections) })
            OnPropertyChanged(name);
        _openReinspectCommand?.RaiseCanExecuteChanged();
    }

    private void RequestReinspect()
    {
        if (_reinspectTarget is not { } capture || Selected is not { } entry) return;
        var device = entry.Record.RecipeId == _project().Id ? _project().Devices.FirstOrDefault(item => item.Id == capture.CameraId) : null;
        var judgment = RunCaptureReinspection.Judge(capture, device?.Camera);
        _firstChanged = null;
        SaveReinspection(entry.Record.Id, capture, judgment);
        BatchReinspectSummary = string.Empty;
        _reinspectTarget = null;
        StatusText = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Reinspect.Done"), CaptureLabel(capture), RunReinspectResult.OutcomeText(judgment));
        NotifyReinspect();
    }

    private RunReinspectResult SaveReinspection(string runId, RunCaptureRecord capture, VirtualCameraImageJudgment judgment)
    {
        var id = "R-" + (++_reinspectSequence).ToString("D3", CultureInfo.InvariantCulture);
        var item = RunReinspectResult.Create(id, runId, capture, judgment, DateTimeOffset.Now);
        _reinspections.Add(item);
        return item;
    }

    private string? ReinspectBlockReason(RunCaptureRecord capture)
    {
        if (capture.PixelFormat == "HeightMapFloat32LE") return T("RunHistory.Reinspect.Unavailable3D");
        if (capture.Pixels is not { Length: > 0 } || capture.ImageError is not null) return T("RunHistory.Reinspect.UnavailableNoImage");
        return null;
    }

    // 재검사 카드 · 상태 줄의 이미지 이름: 카메라 "이름 · 태그"(촬영 목록과 같은 글) · "#번호 스텝 이름" · 사이클 · "촬영 N".
    // 스텝 · 촬영 ID는 쓰지 않는다(사용자 지시 2026-12-03). 스텝을 기록 당시 레시피에서 찾지 못하면 "레시피에 없는 스텝".
    private string CaptureLabel(RunCaptureRecord capture)
    {
        var camera = CaptureCamera(capture);
        var shot = ScreenNames.Capture(capture.AcquisitionId);
        return capture.SequenceLocation is { } location
            ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Reinspect.ImageLabel"), camera,
                ScreenNames.Step(RecipeOf(Selected), location.SequenceId, location.StepId), location.Cycle, shot)
            : camera + " · " + shot;
    }
}

/// <summary>수동 재검사 한 건(시안 manualRequest의 내장 판정 요청). Outcome은 pass · ng · notMeasured.</summary>
public sealed record RunReinspectResult(string Id, string RunId, string AcquisitionId, string Outcome, string ChipText, string DetailText)
{
    public bool IsNg => Outcome == "ng";
    public bool IsPass => Outcome == "pass";

    internal static RunReinspectResult Create(string id, string runId, RunCaptureRecord capture, VirtualCameraImageJudgment judgment, DateTimeOffset at)
    {
        var outcome = judgment.Outcome switch
        {
            VirtualCameraImageJudgmentOutcome.Pass => "pass",
            VirtualCameraImageJudgmentOutcome.Fail => "ng",
            _ => "notMeasured"
        };
        var chip = OpenVisionLanguageService.T("RunHistory.Reinspect.Provider") + " · " + OutcomeText(judgment);
        var measure = judgment.Outcome == VirtualCameraImageJudgmentOutcome.NotMeasurable
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Reinspect.NotMeasurable"),
                OpenVisionLanguageService.T("RunHistory.Reinspect.Reason." + (judgment.NotMeasurableReason ?? "Unknown")))
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Reinspect.Area"), judgment.DefectAreaSquareMillimeters, judgment.MaxDefectAreaSquareMillimeters);
        var original = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.Reinspect.Original"), capture.Verdict ?? OpenVisionLanguageService.T("RunHistory.Missing"));
        // 세션 안 요청 번호(Id "R-001")는 제품 번호(R3-WP002)와 헷갈리므로 화면 글에 넣지 않는다. 목록은 최근 것부터이고 시각으로 구분한다.
        return new(id, runId, capture.AcquisitionId, outcome, chip, $"{at:HH:mm:ss} · {measure} · {original}");
    }

    internal static string OutcomeText(VirtualCameraImageJudgment judgment) => judgment.Outcome switch
    {
        VirtualCameraImageJudgmentOutcome.Pass => "OK",
        VirtualCameraImageJudgmentOutcome.Fail => "NG",
        _ => OpenVisionLanguageService.T("RunHistory.Reinspect.OutcomeNotMeasured")
    };
}

/// <summary>보관된 촬영 한 장을 Gray8 면적 규칙(내장 판정)으로 판정한다. 예외를 던지지 않고 판정 불가로 돌려준다.</summary>
internal static class RunCaptureReinspection
{
    internal static double AreaLimit(VirtualCameraDefinition? camera) =>
        camera?.ImageJudgment?.MaxDefectAreaSquareMillimeters is double configured && double.IsFinite(configured) && configured > 0
            ? configured : ImageSetJudgmentPreparer.DefaultMaxDefectAreaSquareMillimeters;

    internal static VirtualCameraImageJudgment Judge(RunCaptureRecord capture, VirtualCameraDefinition? camera)
    {
        var maxArea = AreaLimit(camera);
        VirtualCameraImageJudgment NotMeasurable(string reason) => new(VirtualCameraImageJudgmentOutcome.NotMeasurable, 0, maxArea, 0, reason);
        if (capture.Pixels is not { Length: > 0 } bytes) return NotMeasurable("Missing");
        byte[]? pixels;
        int width, height;
        try
        {
            if (capture.PixelFormat is "Gray8" or "Mono8" && capture.Width is int w && capture.Height is int h && w > 0 && h > 0 && bytes.LongLength == (long)w * h)
            {
                (pixels, width, height) = (bytes, w, h);
            }
            else
            {
                // 파일에서 온 촬영은 인코딩된 원본 바이트다. PGM은 머리글로, 나머지는 디코더가 형식을 알아낸다.
                var name = bytes.Length > 1 && bytes[0] == (byte)'P' && bytes[1] == (byte)'5' ? "capture.pgm"
                    : "capture" + Path.GetExtension(capture.SourceRelativePath ?? ".png");
                pixels = ImageSetJudgmentPreparer.DecodeGray8(bytes, name, out width, out height);
                if (pixels is null) return NotMeasurable("SideTooLarge");
            }
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException or InvalidOperationException or ArgumentException or OverflowException or System.IO.FileFormatException)
        {
            return NotMeasurable("DecodeFailed");
        }

        var roi = camera?.ImageJudgment?.Roi2D;
        if (roi is not null && (width, height) != (roi.FrameWidth, roi.FrameHeight)) return NotMeasurable("RoiDimensionsMismatch");
        double pitchX, pitchY;
        if (capture.MillimetersPerPixelX is > 0 and var x && double.IsFinite(x) && capture.MillimetersPerPixelY is > 0 and var y && double.IsFinite(y))
            (pitchX, pitchY) = (x, y);
        else
        {
            // 세트 이미지와 같이 카메라 시야 전체를 찍은 것으로 본다(ImageSetJudgmentPreparer와 같은 규칙).
            var fieldWidth = camera?.Geometry?.FieldOfViewWidth ?? new NumericalCameraSettings().FieldOfView;
            var fieldHeight = camera?.Geometry?.FieldOfViewHeight ?? fieldWidth * height / width;
            (pitchX, pitchY) = (fieldWidth / width, fieldHeight / height);
        }
        if (!double.IsFinite(pitchX) || pitchX <= 0 || !double.IsFinite(pitchY) || pitchY <= 0) return NotMeasurable("FieldOfViewInvalid");

        var result = Gray8AreaJudge.Judge(pixels, width, height, pitchX, pitchY, maxArea, roi);
        return result.Outcome switch
        {
            Gray8AreaJudgmentOutcome.Pass => new VirtualCameraImageJudgment(VirtualCameraImageJudgmentOutcome.Pass, result.DefectAreaSquareMillimeters, maxArea, result.DefectPixels)
                .WithProductOffset(result.ProductOffsetXMillimeters, result.ProductOffsetYMillimeters),
            Gray8AreaJudgmentOutcome.Fail => new VirtualCameraImageJudgment(VirtualCameraImageJudgmentOutcome.Fail, result.DefectAreaSquareMillimeters, maxArea, result.DefectPixels)
                .WithProductOffset(result.ProductOffsetXMillimeters, result.ProductOffsetYMillimeters),
            _ => NotMeasurable(result.Outcome.ToString())
        };
    }
}
