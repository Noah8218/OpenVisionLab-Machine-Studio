using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안 historyRetry · rerunNew · rerunReplayCurrent: [다시 시험·비교…] 선택 카드, 새 이미지 재실행, 저장 이미지 재실행과 그 불가 안내.
/// 저장 이미지 재실행은 "이번 실행에만" 저장 이미지를 쓴다. 카메라마다 이 실행의 촬영 이미지를 촬영 순서대로 레시피 폴더(assets/image-sets/RUN-REPLAY-n)에 쓰고,
/// 그 세트를 재생 입력(RunReplayInput)으로 실행 요청에 붙인다. 레시피 문서의 카메라 입력과 이미지 세트 목록은 바꾸지 않는다.
/// 실행 시작 때 MainViewModel이 카메라 입력만 재생 세트로 바꾼 사본으로 런타임 정의를 만들고, 다음 일반 실행에서 레시피 정의로 다시 적용한다.
/// 카메라는 세트를 촬영 순서대로 돌려 쓰므로 같은 레시피 · 같은 투입 수면 같은 순번에 같은 이미지가 들어간다.
/// </summary>
public sealed partial class RunAnalysisViewModel
{
    private bool _retryChoiceOpen;
    private string? _retryNoticeKey;
    private RunReplayPlan? _replayBlocked;
    private string? _sampleOrderErrorKey;
    private RelayCommand? _openRetryChoiceCommand;
    private RelayCommand? _closeRetryChoiceCommand;
    private AsyncRelayCommand? _rerunNewCommand;
    private AsyncRelayCommand? _rerunReplayCommand;
    private AsyncRelayCommand? _rerunSampleOrderCommand;
    private RelayCommand? _retryCompareCommand;
    private RelayCommand? _closeReplayBlockedCommand;

    /// <summary>지금 적용 설정으로 실행한다. 인자는 이번 실행에만 쓸 투입 수(null이면 레시피 값). MainViewModel이 넣는다.</summary>
    internal Func<int?, Task>? RunAgain { get; set; }

    /// <summary>지금 적용 설정으로 실행하되 촬영에는 재생 입력을 쓴다. 인자는 (투입 수, 재생 입력). MainViewModel이 넣는다.</summary>
    internal Func<int?, RunReplayInput, Task>? RunReplay { get; set; }

    internal Func<RunSampleOrderInput, Task>? RunSampleOrder { get; set; }
    internal Func<bool>? CanStartRerun { get; set; }
    private bool CanRerun => !_disposed && !IsBusy && !HasUnfinishedChange && IsSameRecipe && _canApply()
        && CanStartRerun?.Invoke() != false;

    /// <summary>지금 레시피 파일 경로. 재생 이미지 폴더(assets/image-sets)를 이 파일 옆에 만든다.</summary>
    internal Func<string?>? ProjectPath { get; set; }

    public bool IsRetryChoiceOpen
    {
        get => _retryChoiceOpen;
        private set
        {
            if (!value) _retryNoticeKey = null;
            if (!SetProperty(ref _retryChoiceOpen, value)) return;
            OnPropertyChanged(nameof(RetryChoiceTitle));
            OnPropertyChanged(nameof(RetryChoiceSummary));
        }
    }

    public string RetryChoiceTitle => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Retry.Title"), SelectedRunLabel)
        + (_retryNoticeKey is { } key ? Environment.NewLine + T(key) : string.Empty);

    public string RetryChoiceSummary
    {
        get
        {
            if (!IsRetryChoiceOpen || Selected is not { Record: var record } entry) return string.Empty;

            var project = _project();
            var settings = record.RecipeId != project.Id ? "RunHistory.DifferentRecipe"
                : entry.AppliedRecipe is not { } applied || applied.Id != record.RecipeId ? "RunHistory.Retry.NoSettings"
                : RunTimingReview.SameTestRecipe(project, applied) ? "RunHistory.Retry.SettingsMatch" : "RunHistory.Retry.SettingsChanged";
            string Recorded(int? value) => value?.ToString(CultureInfo.CurrentCulture) ?? T("RunHistory.Missing");
            var evidence = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Retry.Recorded"),
                Recorded(record.TargetFeedCount), Recorded(record.ActualFeedCount), Recorded(record.GetExecutionConditions()?.Seed));
            var scope = (record.Scope ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var limit = scope.Length == 0 ? "RunHistory.Retry.NoScope"
                : scope.Any(id => !project.Sequences.Any(sequence => sequence.Id == id)) ? "RunHistory.Retry.MissingSequence"
                : "RunHistory.Retry.CurrentScope";
            var summary = T(settings) + Environment.NewLine + evidence + Environment.NewLine + T(limit);
            if (record.TargetFeedCount is null && record.ActualFeedCount is not null && HasSampleOrder)
                summary += Environment.NewLine + T("RunHistory.Retry.SampleFeed");
            return summary;
        }
    }

    public bool HasSavedCaptures => Selected?.Record.Captures.Count > 0;
    public bool HasSampleOrder => RunSampleOrderInput.HasRandomSamples(Selected?.AppliedRecipe);

    public bool IsReplayBlocked => _replayBlocked is not null || _sampleOrderErrorKey is not null;
    public string ReplayBlockedTitle => T(_sampleOrderErrorKey is null ? "RunHistory.Replay.BlockedTitle" : "RunHistory.SampleOrder.BlockedTitle");
    public string ReplayBlockedBody => _sampleOrderErrorKey is { } key ? T(key) : _replayBlocked?.Body(SelectedRunLabel) ?? string.Empty;
    public IReadOnlyList<string> ReplayBlockedLines => _replayBlocked?.Lines ?? [];
    public string ReplayBlockedHint => _replayBlocked?.Hint ?? string.Empty;

    public RelayCommand OpenRetryChoiceCommand => _openRetryChoiceCommand ??= new(_ =>
    {
        SetReplayBlocked(null);
        IsRetryChoiceOpen = true;
    }, _ => Selected is not null && !IsBusy && _canApply());

    public RelayCommand CloseRetryChoiceCommand => _closeRetryChoiceCommand ??= new(_ => IsRetryChoiceOpen = false);

    public AsyncRelayCommand RerunNewCommand => _rerunNewCommand ??= new(_ => RerunRecordedConditionsAsync(newImages: true),
        _ => CanRerun && (RunWithRecordedConditions is not null || RunAgain is not null), ReportError);

    public AsyncRelayCommand RerunReplayCommand => _rerunReplayCommand ??= new(_ => RerunReplayAsync(),
        _ => HasSavedCaptures && !IsBusy && _canApply(), ReportError);

    public AsyncRelayCommand RerunSampleOrderCommand => _rerunSampleOrderCommand ??= new(_ => RerunSampleOrderAsync(),
        _ => HasSampleOrder && RunSampleOrder is not null && !IsBusy && _canApply(), ReportError);

    public RelayCommand RetryCompareCommand => _retryCompareCommand ??= new(_ =>
    {
        IsRetryChoiceOpen = false;
        SelectedEvidenceTabIndex = 3; // 실행 비교 탭
    }, _ => Selected is not null);

    public RelayCommand CloseReplayBlockedCommand => _closeReplayBlockedCommand ??= new(_ => SetReplayBlocked(null));

    // 실행 번호는 화면 공통의 보관 기록 순번(RunNumber). 번호가 없을 때만 시작 시각으로 가리킨다.
    private string SelectedRunLabel => Selected is not { } entry ? string.Empty
        : RunNumber(entry.Record.Id) is { } number
            ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Retry.RunNo"), number)
            : entry.Title;

    private void CloseRerunCards()
    {
        IsRetryChoiceOpen = false;
        SetReplayBlocked(null);
        CloseReinspectCard();
        IsRecordActionsOpen = false;
    }

    private void SetReplayBlocked(RunReplayPlan? plan, string? sampleOrderErrorKey = null)
    {
        _replayBlocked = plan;
        _sampleOrderErrorKey = sampleOrderErrorKey;
        foreach (var name in new[] { nameof(IsReplayBlocked), nameof(ReplayBlockedTitle), nameof(ReplayBlockedBody), nameof(ReplayBlockedLines), nameof(ReplayBlockedHint) }) OnPropertyChanged(name);
    }

    private Task RerunSampleOrderAsync()
    {
        IsRetryChoiceOpen = false;
        if (Selected is not { } entry || !_canApply() || RunSampleOrder is not { } run) return Task.CompletedTask;
        var input = RunSampleOrderInput.Create(entry, _project(), SelectedRunLabel, out var errorKey);
        SetReplayBlocked(null, errorKey);
        return input is null ? Task.CompletedTask : run(input);
    }

    internal async Task RerunReplayAsync()
    {
        IsRetryChoiceOpen = false;
        if (Selected is not { } entry || !_canApply()) return;
        var project = _project();
        var projectPath = ProjectPath?.Invoke();
        var plan = RunReplayPlan.Create(entry.Record, project, projectPath);
        if (!plan.CanRun)
        {
            SetReplayBlocked(plan);
            return;
        }

        SetReplayBlocked(null);
        IsBusy = true;
        RunReplayInput replay;
        var label = SelectedRunLabel;
        try
        {
            using var import = new RunReplayImport(projectPath!, project, label);
            if (await import.ImportAsync(plan.Cameras) is { } error)
            {
                StatusText = error;
                return;
            }

            // 가져오는 동안 레시피가 바뀌었거나 실행이 시작됐으면 실행하지 않는다.
            if (!ReferenceEquals(project, _project()) || !_canApply() || !ReferenceEquals(Selected, entry))
            {
                StatusText = T("RunHistory.Replay.Cancelled");
                return;
            }

            // 같은 레시피 객체 안에서도 가져오는 동안 촬영 대상이 바뀔 수 있다.
            var errors = RunReplayPlan.TargetErrors(entry.Record, project, out _);
            if (errors.Count > 0)
            {
                SetReplayBlocked(new(errors, [], [], []));
                return;
            }

            replay = import.Publish(entry.Record.GetExecutionConditions()) with { Source = entry.Record };
            StatusText = string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.Started"), replay.CameraCount, label);
        }
        finally
        {
            IsBusy = false;
        }

        if (RunReplay is { } run) await run(entry.Record.TargetFeedCount, replay);
    }
}

/// <summary>재생 입력의 카메라 하나: 그 카메라 대신 쓸 이미지 세트(레시피 문서에는 넣지 않는다).</summary>
internal sealed record RunReplayCameraSet(string CameraId, ImageSetDefinition Set);

/// <summary>
/// 저장 이미지 재실행의 재생 입력. 실행 요청에 붙어 이번 실행의 런타임 정의만 바꾼다(실행 시작 때 한 번).
/// RunLabel은 실행 확인 창 · 상태 줄에 보이는 원 실행 이름("#3" 또는 시작 시각)이다.
/// </summary>
internal sealed record RunReplayInput(string RunLabel, IReadOnlyList<RunReplayCameraSet> Cameras, object? ExecutionOptions = null) : IRunInputOverride
{
    public int CameraCount => Cameras.Count;
    internal MachineRunRecord? Source { get; init; }

    /// <summary>카메라 입력만 재생 세트로 바꾼 레시피 사본. 원본 문서는 바꾸지 않는다. 카메라가 사라졌으면 InvalidOperationException.</summary>
    public MachineProjectDocument CreateRuntimeProject(MachineProjectDocument project)
    {
        // 실행 확인 창을 연 뒤 바뀐 연결에도 저장 이미지를 넘기지 않는다.
        var replayPath = false;
        if (Source is not null && RunReplayPlan.TargetErrors(Source, project, out replayPath).FirstOrDefault() is { } error)
            throw new InvalidOperationException(error);

        var store = new ProjectDocumentStore();
        var copy = store.Load(store.Serialize(project));
        if (replayPath)
            copy.SavedCaptureReplay = Source!.Captures.GroupBy(capture => capture.CameraId).ToDictionary(group => group.Key,
                group => (IReadOnlyList<RunCaptureSequenceLocation>)group.Select(capture => capture.SequenceLocation!).OrderBy(location => location.AcceptedOrder).ToArray());
        var sets = copy.ImageSets ??= [];
        foreach (var camera in Cameras)
        {
            var definition = copy.Devices.FirstOrDefault(device => device.Id == camera.CameraId)?.Camera
                ?? throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("RunHistory.Replay.CameraMissing"),
                    string.IsNullOrWhiteSpace(camera.Set.Name) ? OpenVisionLanguageService.T("ScreenName.UnknownDevice") : camera.Set.Name));
            sets.RemoveAll(set => set is not null && string.Equals(set.Id, camera.Set.Id, StringComparison.Ordinal));
            sets.Add(camera.Set);
            definition.ImageSetId = camera.Set.Id;
            definition.NumericalInput = null;
            definition.SingleImageSource = null;
            definition.Generator = null;
        }

        return copy;
    }
}

internal sealed record RunReplayFrame(RunCaptureRecord Capture, string Extension, byte[] Bytes);

internal sealed record RunReplayCamera(VirtualCameraDefinition Camera, string CameraId, string CameraName, IReadOnlyList<RunReplayFrame> Frames);

/// <summary>
/// 저장 이미지 재실행을 시작할 수 있는지와 카메라별 프레임 순서. 빠진 이미지가 하나라도 있으면 시작하지 않는다(최신 이미지나 다른 사이클 이미지로 대신하지 않는다).
/// Reasons는 레시피 단위 이유(다른 레시피 · 저장 안 함), Missing은 촬영 단위 줄("카메라 · 스텝 · n번째 사이클"), Unusable은 이미지는 있으나 재생 입력으로 넣을 수 없는 줄이다.
/// </summary>
internal sealed record RunReplayPlan(IReadOnlyList<string> Reasons, IReadOnlyList<string> Missing, IReadOnlyList<string> Unusable, IReadOnlyList<RunReplayCamera> Cameras)
{
    private static readonly string[] FileExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".pgm"];

    public bool CanRun => Reasons.Count == 0 && Missing.Count == 0 && Unusable.Count == 0 && Cameras.Count > 0;

    public IReadOnlyList<string> Lines => [.. Reasons, .. Missing, .. Unusable];

    public string Body(string runLabel)
    {
        var count = Missing.Count + Unusable.Count;
        if (count == 0) return T("RunHistory.Replay.BlockedBodyRecipe");
        return string.Format(CultureInfo.CurrentCulture, T(Unusable.Count == 0 ? "RunHistory.Replay.BlockedBody" : "RunHistory.Replay.BlockedBodyUnusable"), count, runLabel);
    }

    public string Hint => string.Join(Environment.NewLine, new[]
    {
        Missing.Count > 0 ? T("RunHistory.Replay.HintMissing") : null,
        Unusable.Count > 0 ? T("RunHistory.Replay.HintUnusable") : null,
    }.Where(static text => text is not null));

    internal static RunReplayPlan Create(MachineRunRecord record, MachineProjectDocument project, string? projectPath)
    {
        var missing = new List<string>();
        var reasons = TargetErrors(record, project, out var replayPath, missing);
        var unusable = new List<string>();
        if (string.IsNullOrWhiteSpace(projectPath)) reasons.Add(T("RunHistory.Replay.Unsaved"));
        if (record.Captures.Count == 0) missing.Add(T("RunHistory.Replay.NoCaptures"));

        // 안내 줄은 카메라 · 스텝 · 촬영 ID 대신 장치 이름 · 스텝 이름(없으면 "#번호") · "촬영 N"(사용자 지시 2026-12-03).
        string CameraName(string id) => ScreenNames.DeviceName(project.Devices, id);
        string Where(RunCaptureRecord capture) => capture.SequenceLocation is { } location
            ? string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.Line"), CameraName(capture.CameraId),
                ScreenNames.Step(project, location.SequenceId, location.StepId), location.Cycle)
            : CameraName(capture.CameraId) + " · " + ScreenNames.Capture(capture.AcquisitionId);

        var cameras = new List<RunReplayCamera>();
        foreach (var group in record.Captures.GroupBy(capture => capture.CameraId, StringComparer.Ordinal))
        {
            var camera = project.Devices.FirstOrDefault(device => device.Id == group.Key)?.Camera;
            if (camera is null) continue;

            var frames = new List<RunReplayFrame>();
            foreach (var capture in group.OrderBy(capture => replayPath ? capture.SequenceLocation!.AcceptedOrder : capture.AcquisitionOrdinal ?? long.MaxValue).ThenBy(capture => capture.Tick)
                         .ThenBy(capture => capture.SequenceLocation?.AcceptedOrder ?? long.MaxValue))
            {
                if (capture.Pixels is not { Length: > 0 } pixels || capture.ImageError is not null)
                {
                    missing.Add(Where(capture));
                    continue;
                }

                if (ToFrame(capture, pixels) is { } frame) frames.Add(frame);
                else unusable.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.LineUnusable"), Where(capture), capture.PixelFormat ?? "?"));
            }

            cameras.Add(new(camera, group.Key, CameraName(group.Key), frames));
        }

        return new(reasons, missing, unusable, reasons.Count == 0 ? cameras : []);
    }

    internal static List<string> TargetErrors(MachineRunRecord record, MachineProjectDocument project, out bool replayPath, List<string>? missing = null)
    {
        replayPath = false;
        var errors = new List<string>();
        if (record.RecipeId != project.Id) errors.Add(T("RunHistory.Replay.DifferentRecipe"));
        var applied = new Lazy<MachineProjectDocument?>(() => RunHistoryViewModel.LoadAppliedRecipe(record.AppliedRecipeJson));
        string RecordedName(string id) => RunResultSummaryViewModel.CameraName(applied.Value ?? project, id);
        string Unmatched(string id) => string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.UnmatchedTrigger"), RecordedName(id));

        // 같은 스텝의 여러 사이클은 한 번만 대조한다. 같은 위치에 서로 다른 카메라가 기록됐다면 둘 다 검사한다.
        var targets = record.Captures.Select(c => (SequenceId: c.SequenceLocation?.SequenceId ?? string.Empty,
            StepId: c.SequenceLocation?.StepId ?? string.Empty, c.CameraId)).ToHashSet();
        var participating = (record.Steps ?? []).Select(step => step.SequenceId)
            .Concat((record.StepDurations ?? []).Select(step => step.SequenceId))
            .Concat(targets.Select(target => target.SequenceId)).Where(id => !string.IsNullOrWhiteSpace(id)).ToHashSet(StringComparer.Ordinal);
        var sequences = project.Sequences.Where(sequence => sequence is not null).ToArray();
        var sequenceIds = sequences.ToLookup(sequence => sequence.Id);
        var steps = sequences.SelectMany(sequence => sequence.Steps.Where(step => step is not null)
            .Select(step => (Sequence: sequence, Step: step))).ToArray();
        var byLocation = steps.ToLookup(item => (item.Sequence.Id, item.Step.Id));
        var triggers = steps.Where(item => item.Step.Action == SequenceStepAction.TriggerCamera
            && (participating.Count == 0 || participating.Contains(item.Sequence.Id))).ToArray();
        var located = record.Captures.Any(capture => capture.SequenceLocation is not null);
        foreach (var group in targets.GroupBy(target => target.CameraId))
        {
            var cameras = project.Devices.Where(device => device.Id == group.Key).Take(2).ToArray();
            if (cameras.Length > 1 || string.IsNullOrWhiteSpace(group.Key)) errors.Add(Unmatched(group.Key));
            else if (cameras.FirstOrDefault() is not { Kind: DeviceKind.Camera, Camera: not null })
                errors.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.CameraMissing"), RecordedName(group.Key)));

            foreach (var (sequenceId, stepId, cameraId) in group)
            {
                // 위치가 없는 옛 기록은 이 카메라를 촬영하는 스텝이 하나일 때만 대응할 수 있다.
                var candidates = located ? byLocation[(sequenceId, stepId)].ToArray()
                    : triggers.Where(item => item.Step.TargetId == cameraId).ToArray();
                if (candidates is not [(var sequence, var step)] || step.Action != SequenceStepAction.TriggerCamera
                    || string.IsNullOrWhiteSpace(sequence.Id) || string.IsNullOrWhiteSpace(step.Id)
                    || sequenceIds[sequence.Id].Count() != 1 || byLocation[(sequence.Id, step.Id)].Count() != 1)
                {
                    errors.Add(Unmatched(cameraId));
                    continue;
                }

                if (step.TargetId != cameraId)
                    errors.Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.CameraChanged"),
                        ScreenNames.Step(sequence, step.Id), RecordedName(cameraId), ScreenNames.Device(project, step.TargetId)));
            }
        }

        // 스냅숏 기반 Steps는 긴 실행에서 잘린다. 실제 완료 횟수와 대조할 수 있는 실행만 미방문 분기를 허용한다.
        var completions = (record.StepDurations ?? []).ToLookup(step => (step.SequenceId, step.StepId));
        var captures = record.Captures.ToLookup(capture => (capture.SequenceLocation?.SequenceId, capture.SequenceLocation?.StepId));
        var unvisited = false;
        foreach (var (sequence, step) in triggers)
        {
            if (!participating.Contains(sequence.Id)) continue;
            var key = (sequence.Id, step.Id);
            var count = located ? captures[key].Count() : record.Captures.Count(capture => capture.CameraId == step.TargetId);
            var visits = completions[key].ToArray();
            if (visits.Length > 1 || visits.Length == 1 && visits[0].Completions != count
                || count == 0 && record.Steps?.Any(item => item.SequenceId == sequence.Id && item.StepId == step.Id) == true)
                (missing ?? errors).Add(string.Format(CultureInfo.CurrentCulture, T("RunHistory.Replay.LineStepMissing"),
                    ScreenNames.DeviceName(project.Devices, step.TargetId), ScreenNames.Step(sequence, step.Id)));
            else if (count == 0) unvisited = true;
        }

        if (errors.Count > 0 || missing?.Count > 0) return errors;
        // 미방문 촬영이 없던 정상 재생에는 추가 비교를 적용하지 않는다. 미방문 스텝을 지운 경우는 원본에서 찾는다.
        if (!unvisited && (!located || completions.Count == 0 || applied.Value?.Sequences.Any(sequence =>
                participating.Contains(sequence.Id) && sequence.Steps.Any(step => step.Action == SequenceStepAction.TriggerCamera
                    && !captures.Contains((sequence.Id, step.Id)))) != true)) return errors;
        if (record.Outcome != "Completed" || applied.Value is not { } original || original.Id != record.RecipeId
            || !original.Sequences.Any(sequence => sequence.Steps.Any(step => step.FailureStepId is { Length: > 0 }
                && completions[(sequence.Id, step.Id)].Any(visit => visit.Completions > 0)))
            || record.Captures.Any(c => c.SequenceLocation is not { Cycle: > 0, Occurrence: > 0 } location
                || !completions.Contains((location.SequenceId, location.StepId)))
            || record.Captures.OrderBy(c => c.SequenceLocation!.AcceptedOrder).Where((c, index) => c.SequenceLocation!.AcceptedOrder != index + 1).Any())
        {
            errors.Add(T("RunHistory.Replay.PathUnknown"));
            return errors;
        }

        if (JsonSerializer.Serialize(project.Sequences) != JsonSerializer.Serialize(original.Sequences)
            || project.Simulation.AutomaticRun?.SequenceId != original.Simulation.AutomaticRun?.SequenceId)
            errors.Add(T("RunHistory.SampleOrder.Path"));
        else replayPath = true;

        return errors;
    }

    // 파일에서 온 촬영은 원래 바이트를 그대로 쓰고, 합성 촬영의 Gray8 원시 픽셀은 PGM(P5)으로 감싼다.
    // 3D 높이맵(HeightMapFloat32LE)은 넣지 않는다: 런타임의 이미지 세트 입력은 2D 파일을 Gray8로 읽어 내장 판정하며,
    // 높이맵은 합성 수치 입력이나 등록 기준 높이 한 장으로만 들어간다. 기록된 높이맵을 다시 넣으려면 가상 카메라에 새 입력 종류가 필요하다.
    private static RunReplayFrame? ToFrame(RunCaptureRecord capture, byte[] pixels)
    {
        var extension = Path.GetExtension(capture.SourceRelativePath ?? string.Empty).ToLowerInvariant();
        if (FileExtensions.Contains(extension)) return new(capture, extension, pixels);
        if (capture.PixelFormat is "Gray8" or "Mono8" && capture.Width is int width && width > 0 && capture.Height is int height && height > 0
            && pixels.LongLength == (long)width * height)
        {
            var header = Encoding.ASCII.GetBytes(string.Format(CultureInfo.InvariantCulture, "P5\n{0} {1}\n255\n", width, height));
            return new(capture, ".pgm", [.. header, .. pixels]);
        }

        return null;
    }

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
