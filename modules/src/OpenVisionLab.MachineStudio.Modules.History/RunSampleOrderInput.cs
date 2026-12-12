using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>실행 당시 카메라별 시편 순서만 다시 사용한다. 현재 레시피의 촬영 설정과 원래 실행 기록은 그대로 둔다.</summary>
internal sealed class RunSampleOrderInput : IRunInputOverride
{
    private const string Settings = "RunHistory.SampleOrder.Settings";
    private const string Captures = "RunHistory.SampleOrder.Captures";
    private const string CapturePath = "RunHistory.SampleOrder.Path";
    private readonly MachineProjectDocument _applied;
    private readonly Dictionary<string, IReadOnlyList<string>> _order = new(StringComparer.Ordinal);

    private RunSampleOrderInput(MachineProjectDocument applied, string label, int feed, object? conditions)
    {
        _applied = applied;
        RunLabel = label;
        FeedCount = feed;
        ExecutionOptions = conditions;
    }

    public string RunLabel { get; }
    public int CameraCount => _order.Count;
    public object? ExecutionOptions { get; }
    public bool LocksFeedCount => true;
    public string? MethodText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunHistory.SampleOrder.Method"), RunLabel);
    internal int FeedCount { get; }

    internal static bool HasRandomSamples(MachineProjectDocument? project) =>
        project?.Devices.Any(device => SpecimenCatalog.TryParseRandom(IndustrialSampleLibrary.ActiveSelection(device.Camera), out _)) == true;

    internal static RunSampleOrderInput? Create(RunHistoryEntry entry, MachineProjectDocument project, string label, out string? errorKey)
    {
        var record = entry.Record;
        errorKey = "RunHistory.Replay.DifferentRecipe";
        if (string.IsNullOrWhiteSpace(record.RecipeId) || record.RecipeId != project.Id) return null;
        errorKey = "RunHistory.SampleOrder.Incomplete";
        if (record.Outcome != "Completed" || (record.TargetFeedCount ?? record.ActualFeedCount) is not int feed
            || feed is < 1 or > 100 || record.ActualFeedCount is int actual && actual != feed) return null;

        errorKey = Settings;
        if (entry.AppliedRecipe is not { } applied || applied.Id != record.RecipeId || !HasRandomSamples(applied)) return null;
        var input = new RunSampleOrderInput(applied, label, feed, record.GetExecutionConditions());
        if (!input.Matches(project)) return null;

        errorKey = Captures;
        var expected = record.FinalProductLedger is { IsObserved: true } ledger
            ? ledger.RunProductIds
            : record.Products.Where(product => product.IdentityKind == "Instance").Select(product => product.Id).ToArray();
        if ((record.FinalProductLedger?.IsObserved == true || expected.Count > 0) && expected.Count != feed) return null;
        // 한 개만 투입한 옛 기록은 촬영에 제품 번호가 없어도 누구의 시편인지 분명하다.
        var onlyProduct = feed == 1
            ? expected.FirstOrDefault() ?? record.Captures.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.ProductId))?.ProductId ?? string.Empty
            : null;
        var assignments = new Dictionary<(string Sector, string Product), string>();
        var products = new HashSet<string>(StringComparer.Ordinal);
        var shots = new HashSet<(string CameraId, string AcquisitionId)>();
        var captures = record.Captures.ToLookup(capture => capture.CameraId, StringComparer.Ordinal);
        if (captures.Any(group => group.Any(capture => capture.IndustrialSampleKey is not null)
            && !applied.Devices.Any(device => device.Id == group.Key && IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null))) return null;
        foreach (var device in applied.Devices)
        {
            if (!SpecimenCatalog.TryParseRandom(IndustrialSampleLibrary.ActiveSelection(device.Camera), out var sector)) continue;
            var keys = new List<string>();
            // 새 사이클에서 촬영 번호가 다시 1부터 매겨질 수 있다.
            foreach (var capture in captures[device.Id].OrderBy(capture => capture.Tick)
                         .ThenBy(capture => capture.SequenceLocation?.AcceptedOrder ?? long.MaxValue).ThenBy(capture => capture.AcquisitionOrdinal))
            {
                var key = capture.IndustrialSampleKey;
                var product = string.IsNullOrWhiteSpace(capture.ProductId) ? onlyProduct : capture.ProductId;
                if (product is null || key is null
                    || !SpecimenCatalog.TryParseKey(key, out var recordedSector, out _) || recordedSector != sector) return null;
                if (!string.IsNullOrWhiteSpace(capture.AcquisitionId) && !shots.Add((device.Id, capture.AcquisitionId))) return null;
                var identity = (sector, product);
                if (!assignments.TryAdd(identity, key) && assignments[identity] != key) return null;
                products.Add(product);
                keys.Add(key);
            }
            if (keys.Count == 0 || !input._order.TryAdd(device.Id, keys.ToArray())) return null;
        }
        if (products.Count != feed || expected.Count > 0 && !products.SetEquals(expected)) return null;
        // 장면 기록은 일부만 남을 수 있다. 기록된 촬영마다 그 카메라의 시편 번호가 한 건씩 있어야 한다.
        foreach (var scene in record.SceneEvents ?? [])
            if (scene.Kind == "capture" && scene.CameraId is { } camera && input._order.ContainsKey(camera)
                && !string.IsNullOrWhiteSpace(scene.AcquisitionId) && !shots.Remove((camera, scene.AcquisitionId))) return null;

        errorKey = CapturePath;
        if (!input.MatchesCapturePath(project)) return null;
        errorKey = null;
        return input;
    }

    public MachineProjectDocument CreateRuntimeProject(MachineProjectDocument project)
    {
        // 확인 창을 연 뒤 카메라 선택이 달라져도 다른 산업군에서 다시 뽑지 않는다.
        if (!Matches(project)) throw new InvalidOperationException(OpenVisionLanguageService.T(Settings));
        if (!MatchesCapturePath(project)) throw new InvalidOperationException(OpenVisionLanguageService.T(CapturePath));
        var store = new ProjectDocumentStore();
        var copy = store.Load(store.Serialize(project));
        foreach (var device in copy.Devices.Where(device => IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null))
            device.Camera!.IndustrialSampleFingerprint ??= _applied.Devices.First(recorded => recorded.Id == device.Id).Camera!.IndustrialSampleFingerprint;
        copy.IndustrialSampleReplay = _order;
        return copy;
    }

    private bool Matches(MachineProjectDocument project)
    {
        if (_applied.Id != project.Id) return false;
        var current = project.Devices.Where(device => IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null).ToArray();
        var recorded = _applied.Devices.Where(device => IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null).ToArray();
        return current.Length == recorded.Length && recorded.All(device => current.Any(candidate => candidate.Id == device.Id
            && IndustrialSampleLibrary.ActiveSelection(candidate.Camera) == IndustrialSampleLibrary.ActiveSelection(device.Camera)
            && (candidate.Camera!.IndustrialSampleFingerprint is not { } currentHash || device.Camera!.IndustrialSampleFingerprint is not { } recordedHash
                || string.Equals(currentHash, recordedHash, StringComparison.OrdinalIgnoreCase))));
    }

    private bool MatchesCapturePath(MachineProjectDocument project) =>
        _applied.MaterialFlow?.Enabled == project.MaterialFlow?.Enabled && CaptureSteps(_applied).SequenceEqual(CaptureSteps(project));

    // 선택 촬영이나 재검은 제품 수로 횟수를 추정할 수 없다. 두 레시피에서 실제로 진입 가능한 촬영과 제품 이동 연결만 비교한다.
    private IEnumerable<CaptureStep> CaptureSteps(MachineProjectDocument project)
    {
        bool Participates(SequenceStepDefinition? step) => step is not null && (
            step.Action == SequenceStepAction.TriggerCamera && step.TargetId is not null && _order.ContainsKey(step.TargetId)
            || step.Action is SequenceStepAction.FeedWorkpiece or SequenceStepAction.EjectWorkpiece
                or SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece
                or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.CallSubsequence);

        var sequences = project.Sequences.Where(sequence => sequence?.Steps is { Count: > 0 }).ToArray();
        var root = project.Simulation.AutomaticRun?.SequenceId;
        var unitRun = sequences.Any(sequence => sequence.Id == root && sequence.UnitId is not null);
        var pending = new Queue<SequenceDefinition>(sequences
            .Where(sequence => root is null || sequence.Id == root || unitRun && sequence.UnitId is not null)
            .OrderBy(sequence => sequence.Id, StringComparer.Ordinal));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var sequence))
        {
            if (!seen.Add(sequence.Id) || !sequence.Steps.Any(Participates)) continue;
            var steps = sequence.Steps;
            var byId = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < steps.Count; i++)
                if (steps[i]?.Id is { Length: > 0 } id) byId.TryAdd(id, i);

            // 표시 이름과 스텝 번호 대신 연결을 따라 처음 만난 순서로 번호를 붙인다. 반복 연결도 한 번만 방문한다.
            var positions = new Dictionary<int, int>();
            var route = new Queue<int>();
            int Index(string? id, int fallback) => string.IsNullOrWhiteSpace(id) ? fallback : byId.GetValueOrDefault(id, -1);
            int Follow(string? id, int fallback = -1)
            {
                int index = Index(id, fallback);
                for (int count = 0; count < steps.Count && index >= 0 && index < steps.Count; count++)
                {
                    var step = steps[index];
                    if (step is null || step.Action is SequenceStepAction.Complete or SequenceStepAction.None) break;
                    if (Participates(step) || !string.IsNullOrWhiteSpace(step.FailureStepId) || !string.IsNullOrWhiteSpace(step.ErrorStepId))
                    {
                        if (positions.TryAdd(index, positions.Count)) route.Enqueue(index);
                        return positions[index];
                    }
                    index = Index(step.NextStepId, index + 1);
                }
                return -1;
            }

            Follow(null, 0);
            while (route.TryDequeue(out int index))
            {
                var step = steps[index];
                if (step.Action == SequenceStepAction.CallSubsequence && sequences.FirstOrDefault(candidate => candidate.Id == step.TargetId) is { } child)
                    pending.Enqueue(child);
                var parameter = step.Action is SequenceStepAction.Loop or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange
                    or SequenceStepAction.EjectUnitWorkpiece ? step.Parameter : null;
                var product = string.IsNullOrWhiteSpace(step.WorkpieceComponentId) ? null : step.WorkpieceComponentId;
                int? maxCorrections = step.Action == SequenceStepAction.CorrectPose ? step.MaxCorrections ?? 2 : null;
                yield return new CaptureStep(sequence.Id, sequence.UnitId, step.Action, step.TargetId, product, step.DestinationUnitId,
                    step.MaterialPositionId, parameter, maxCorrections, Follow(step.NextStepId, index + 1),
                    Follow(step.FailureStepId), Follow(step.ErrorStepId), Follow(step.CorrectionCaptureStepId));
            }
        }
    }

    private readonly record struct CaptureStep(string SequenceId, string? UnitId, SequenceStepAction Action, string TargetId,
        string? Workpiece, string? Destination, string? Position, string? Parameter, int? MaxCorrections, int Next, int Failure, int Error, int Recapture);
}
