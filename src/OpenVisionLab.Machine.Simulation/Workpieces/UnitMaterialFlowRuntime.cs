using System.Collections.Immutable;
using System.Globalization;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Simulation.Workpieces;

public sealed record UnitMaterialFlowConfiguration(bool Enabled, string WorkpieceName, string OkRoute, string NgRoute,
    IReadOnlyList<string> UnitIds, IReadOnlyDictionary<string, IReadOnlyList<string>> InspectionCameraIds,
    IReadOnlyDictionary<string, string> ConveyorUnitIds, int? TotalFeedCount = null,
    IReadOnlyList<UnitMaterialPositionConfiguration>? Positions = null, NgSampleRule NgSampleRule = NgSampleRule.None,
    IReadOnlyList<UnitMaterialPusherConfiguration>? Pushers = null, string? NgCameraId = null, bool IndependentFeed = false, bool SampleByWholeRunOrdinal = false)
{
    public IReadOnlyDictionary<string, LayoutRuntimeSize>? Footprints { get; init; }
    public IReadOnlySet<string>? SingleSupplyUnitIds { get; init; }
    public IReadOnlySet<string>? TableSupplyUnitIds { get; init; }

    internal static bool CanDeclareHandoffAcknowledgement(UnitMaterialFlowConfiguration? material,
        IReadOnlyList<CompiledSequence> sequences, UnitOperationStep sender) =>
        MaterialFlowRuntimeProviders.Factory?.CanDeclareHandoffAcknowledgement(material, sequences, sender) == true;
}

public sealed record UnitMaterialPositionConfiguration(string UnitId, bool IsExit, string ConveyorId, string? Route, string Name, string? Id = null, double X = 0, double Y = 0, double Width = 80, double Height = 0)
{
    public MaterialSlotDefinition? Slots { get; init; }
    public double RotationDegrees { get; init; }
}

public sealed record MaterialPositionSnapshot(string Id, string Name, int Index, int Capacity, int Remaining,
    int Row, int Column, double X, double Y, double AxisPosition, string State, IReadOnlyList<string?> Occupants)
{
    public int? NextPickCell { get; init; }
    public double RotationDegrees { get; init; }
    public string UnitId { get; init; } = "";
    public bool IsExit { get; init; }
    public MaterialSlotKind Kind { get; init; }
    public IReadOnlyList<MaterialCellSnapshot> Cells { get; init; } = [];
}

public sealed record MaterialCellSnapshot(int Row, int Column, double X, double Y, string? InstanceId);

public sealed record MaterialHandoffSnapshot(string InstanceId, string PositionId, string SourceUnitId,
    string DestinationUnitId, string Action, TimeSpan Elapsed)
{
    public int Ordinal { get; init; }
    public string? RobotId { get; init; }
}

internal enum NamedInletPlacement { Unavailable, Occupied, Placed }

/// <summary>R5ZJ3: 장착 없는 실린더(푸셔)의 전진 명령 채널과 자리. 그 유닛의 NG 배출 위치 가운데 가장 가까운 곳을 고르는 데 쓴다.</summary>
public sealed record UnitMaterialPusherConfiguration(string UnitId, string ExtendChannelId, double X, double Y, string? DeviceId = null, string? ContactExitId = null)
{
    public string? RetractedChannelId { get; init; }
    public IReadOnlyList<string>? DeclaredExitIds { get; init; }
}
/// <summary>FixedOkCycles/FixedNgCycles: 흐름이 꺼진 고정 지그의 사이클 판정 수(배출된 것은 제외). 저장 전용이다.</summary>
public sealed record UnitMaterialSupplySnapshot(int? TargetCount, int FedCount, int ExitedCount, bool HasInFlight, int FixedOkCycles = 0, int FixedNgCycles = 0)
{
    internal long SuccessfulFeedCount { get; init; }
}

public sealed record UnitMaterialSlotSnapshot(string UnitId, string? InstanceId, string State, string? DestinationUnitId,
    double TransferProgress, string? Verdict, int InspectionCount, int RequiredInspectionCount, string WorkpieceName = "", double? X = null, double? Y = null, bool NgSample = false, double Yaw = 0)
{
    /// <summary>The departing carrier position, in the same coordinates as X/Y, at transfer start.</summary>
    public double? TransferStartX { get; init; }
    public LayoutRuntimeSize? Footprint { get; init; }
    public double? TransferStartY { get; init; }
    public double PlacementX { get; init; }
    public double PlacementY { get; init; }

    /// <summary>Products waiting to be received by this unit in FIFO order, excluding the occupied slot.</summary>
    public ImmutableArray<string> QueuedInstanceIds { get; init; } = [];
}

public sealed record UnitMaterialExitSnapshot(string InstanceId, string UnitId, string? Verdict, string Route, bool NgSample = false, string? ExitId = null, string? PusherId = null)
{
    public string? SourcePositionId { get; init; }
    public int? SourceRow { get; init; }
    public int? SourceColumn { get; init; }
    public int? SourceSlot { get; init; }
    public int? DestinationRow { get; init; }
    public int? DestinationColumn { get; init; }
}

/// <summary>Owns capacity-one unit slots, reservations, instance-correlated results and the per-run feed-count / NG-sample overrides on the simulation thread.</summary>
public class UnitMaterialFlowRuntime
{
    internal const string IncompleteInspectionEjectMessage = "배출 전에 필요한 검사가 모두 끝나야 합니다";
    private readonly UnitMaterialFlowConfiguration _configuration;
    private readonly Dictionary<string, UnitMaterialPositionConfiguration[]> _feedInlets;
    private readonly Dictionary<string, Slot> _slots;
    private readonly Dictionary<string, Dictionary<string, bool>> _unitResults;
    private readonly Dictionary<string, HashSet<string>> _unitStartedCameras;
    // 흐름이 꺼진 유닛(고정 지그)의 UnjudgedNg(Piece.UnjudgedNg 설명 참고). 배출 · 실행 초기화 때 비운다.
    private readonly Dictionary<string, HashSet<string>> _unitUnjudgedNg;
    private readonly Dictionary<(string UnitId, string CameraId), (string? InstanceId, bool Passed)> _generatedVisionGroups = new();
    private (string UnitId, string CameraId, GeneratedVisionAggregation Mode)? _generatedVisionReadScope;
    private readonly List<UnitMaterialExitSnapshot> _exits = new();
    private readonly string[] _requiredCameras;
    private IReadOnlySet<string>? _managedImageCameras;
    // 레시피 NG 카메라 판정용 라인 전체 카메라: 유닛 순서(UnitIds)대로 각 유닛의 촬영 카메라를 잇고, 유닛 목록 밖 카메라를 뒤에 붙인다(중복 없음).
    private int _fixedOkCycles, _fixedNgCycles;
    // 흐름이 꺼진 유닛의 현재 결과 묶음을 센 판정("OK"/"NG"). 배출되면 "EJECTED"로 바꿔 같은 묶음이 다시 세지지 않게 한다.
    private readonly Dictionary<string, string> _fixedCounted = new(StringComparer.Ordinal);
    private int _ordinal;
    // 자동 반복 실행에서 앞 사이클까지 투입한 수. NG 샘플 규칙 순번에만 더한다(ResetCycle 참고).
    private long _successfulFeedCount;
    private string _runId = "unstarted";

    public UnitMaterialFlowRuntime(UnitMaterialFlowConfiguration configuration) : this(configuration, static () => new Slot()) { }

    internal UnitMaterialFlowRuntime(UnitMaterialFlowConfiguration configuration, Func<Slot> createSlot)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _feedInlets = (configuration.Positions ?? []).Where(position => !position.IsExit)
            .GroupBy(position => position.UnitId).ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        if (configuration.TotalFeedCount is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(configuration), "Total supply must be from 1 to 100.");
        _slots = configuration.UnitIds.ToDictionary(id => id, _ => createSlot(), StringComparer.Ordinal);
        _unitResults = configuration.UnitIds.ToDictionary(id => id, _ => new Dictionary<string, bool>(StringComparer.Ordinal), StringComparer.Ordinal);
        _unitStartedCameras = configuration.UnitIds.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        _unitUnjudgedNg = configuration.UnitIds.ToDictionary(id => id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        _requiredCameras = configuration.InspectionCameraIds.Values.SelectMany(ids => ids).Distinct(StringComparer.Ordinal).ToArray();
    }

    public bool Enabled => _configuration.Enabled;
    internal UnitMaterialFlowConfiguration Configuration => _configuration;
    internal IReadOnlyDictionary<string, Slot> Slots => _slots;
    internal IReadOnlyDictionary<string, UnitMaterialPositionConfiguration[]> FeedInlets => _feedInlets;
    internal IReadOnlyList<string> RequiredCameras => _requiredCameras;
    internal int Ordinal => _ordinal;
    internal string NextProductId => $"{_runId}/WP{_ordinal + 1:000}";

    internal virtual int? IndependentFeedBudget => null;
    internal virtual bool UsesIndependentFeed => false;
    internal virtual bool IsShuttleUnit(string unitId) => false;
    public virtual bool HasInFlight => _slots.Values.Any(slot => slot.Piece is not null);
    internal virtual bool CanCompleteAtNamedFeedLimit(string? completingUnit, string? completingStep) => false;

    private int? _feedCountOverride;
    internal virtual int? TotalFeedCount =>
        RequestedFeedCount ?? (_configuration.SingleSupplyUnitIds is { Count: > 0 } fixedJigs && fixedJigs.Count == _slots.Count ? fixedJigs.Count : null);
    internal int? RequestedFeedCount => _feedCountOverride ?? _configuration.TotalFeedCount;
    internal virtual int? SupplyTargetCount => TotalFeedCount;

    /// <summary>고정 지그 유닛 시퀀스의 이번 실행 사이클 수. 사이클마다 1개를 투입하므로 투입 수와 같다.
    /// 컴파일 때 반복 수는 레시피 투입 수라, 이번 실행 투입 수(조건 일괄 실행 등)가 더 크면 이 값이 없을 때 앞 사이클에서 끝난다.</summary>
    internal virtual int? FixedJigCycleBudget(string unitId) =>
        Enabled && !UsesIndependentFeed && _configuration.SingleSupplyUnitIds?.Contains(unitId) == true ? TotalFeedCount : null;

    // A single supply unit repeats once per product. Keep its sequence and supply limit in sync
    // when a run requests a different count. Multi-unit transfers have separate completion rules.
    internal int? SingleUnitCycleBudget(string unitId) =>
        Enabled && !UsesIndependentFeed && _configuration.UnitIds.Count == 1 && _configuration.UnitIds[0] == unitId
            && (_configuration.TotalFeedCount is not null || _configuration.TableSupplyUnitIds?.Contains(unitId) == true)
                ? _feedCountOverride : null;

    public UnitMaterialSupplySnapshot Supply => new(
        SupplyTargetCount,
        _ordinal, _exits.Count, HasInFlight, _fixedOkCycles, _fixedNgCycles)
    {
        SuccessfulFeedCount = _successfulFeedCount,
    };
    internal bool SupplyExhausted => Enabled && TotalFeedCount is { } count && _ordinal >= count;

    /// <summary>이번 실행에만 투입 수를 바꾼다(null이면 해제). Reset(runId)에서는 유지되고 엔진 초기화에서 해제된다.</summary>
    public void SetFeedCountOverride(int? count)
    {
        if (count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(count), "Total supply must be from 1 to 100.");
        _feedCountOverride = count;
    }

    public virtual void SetNgSampleOverride(bool force, string? cameraId) { }

    private CaptureConditionValues? _captureCondition;
    private Dictionary<string, (double X, double Y, double Rotation)>? _placements;

    /// <summary>이번 실행에만 제품 위치 편차(WpDx/WpDz, mm)를 적용한다. Reset(runId)에서는 유지되고 엔진 초기화에서 해제된다.</summary>
    public void SetCaptureCondition(CaptureConditionValues? values) => _captureCondition = values;

    public CaptureConditionValues? CaptureCondition => _captureCondition;

    /// <summary>스냅샷 슬롯 X에 더하는 제품 위치 편차(mm). 조건이 없으면 0.</summary>
    public double CaptureOffsetX => _captureCondition?.WpDx ?? 0;

    /// <summary>스냅샷 슬롯 Y에 더하는 제품 위치 편차(mm). 조건이 없으면 0.</summary>
    public double CaptureOffsetY => _captureCondition?.WpDz ?? 0;

    /// <summary>(유닛, 제품 인스턴스) → 제품 중심 장면 좌표(편차 적용 전). 배출 영역 판정에만 쓰며 없으면 그 판정을 건너뛴다.</summary>
    public Func<string, string?, (double X, double Y)?>? PiecePose { get; set; }

    internal Func<string, string, string, string, bool>? HasPusherContact { get; set; }
    internal Func<UnitMaterialPositionConfiguration, string?, string, WorkpieceInspectionState, NamedInletPlacement>? PlaceNamedInlet { get; set; }
    internal Func<string, string, string, bool>? OnNamedFeedBelt { get; set; }
    internal Action? ClearRetainedFeedBodies { get; set; }
    internal Func<string, bool>? ReadMaterialInput { get; set; }
    internal Func<string, double?>? ReadMaterialAxis { get; set; }
    internal Func<UnitMaterialPositionConfiguration, string, double, double, bool>? StoreBufferBody { get; set; }
    internal Func<UnitMaterialPositionConfiguration, string, string, bool>? ReceiveBufferBody { get; set; }
    internal Action<string, string, double, double>? PlaceMaterialBody { get; set; }
    internal Func<string, string, bool>? IsReleasedProduct { get; set; }
    internal Func<string, string, bool>? IsDroppedProduct { get; set; }
    internal Action? ResetMaterialBodies { get; set; }
    internal Func<TimeSpan>? MaterialSimulationTime { get; set; }
    internal Func<string, string?>? MaterialRobot { get; set; }
    internal Func<UnitOperationStep, string, bool>? OmitHandoffAcknowledgement { get; set; }

    public IReadOnlyList<UnitMaterialExitSnapshot> Exits => _exits.ToArray();
    public virtual IReadOnlyList<MaterialHandoffSnapshot> Handoffs => [];
    public string? InstanceId(string unitId) => _slots.GetValueOrDefault(unitId)?.Piece?.Id;

    internal void SetProductImageInspectionRoutes(IReadOnlyList<AutomaticImageInspectionRoute> routes) =>
        _managedImageCameras = routes.Count == 0 ? null : routes.Select(route => route.CameraId).ToHashSet(StringComparer.Ordinal);

    internal ProductImageInspectionPath? ImageInspectionPath(string unitId) => _slots.GetValueOrDefault(unitId)?.Piece?.ImageInspections;

    internal int? ProductFeedOrdinal(string unitId, string instanceId) =>
        _slots.GetValueOrDefault(unitId)?.Piece is { } piece && piece.Id == instanceId ? piece.FeedOrdinal : null;

    internal virtual string? PendingHandoffProduct(string unitId, string? stepId) => null;

    internal (double X, double Y, double Rotation) Placement(string unitId, string? instanceId) =>
        _placements is not null && _slots.GetValueOrDefault(unitId)?.Piece is { } piece && piece.Id == instanceId ? Placement(piece.Id) : default;

    internal (double X, double Y, double Rotation) Placement(string instanceId) => _placements?.GetValueOrDefault(instanceId) ?? default;

    internal bool HasPlacement => _placements is { Count: > 0 };

    internal void SetPlacement(string unitId, string instanceId, (double X, double Y, double Rotation) placement)
    {
        if (_slots.GetValueOrDefault(unitId)?.Piece?.Id != instanceId) return;
        if (placement == default) _placements?.Remove(instanceId);
        else (_placements ??= new(StringComparer.Ordinal))[instanceId] = placement;
    }

    public void Reset(string runId)
    {
        _successfulFeedCount = 0;
        ResetCycle(runId);
    }

    /// <param name="continueSampling">자동 반복 실행의 다음 사이클이면 true: 제품 번호(WP001…)는 새 실행에서 다시 세지만,
    /// NG 샘플 규칙("3개마다")과 NG 카메라 차례는 앞 사이클의 투입 순번에 이어서 센다. 새로 시작한 실행이면 false로 처음부터 센다.</param>
    internal void ResetCycle(string runId, bool continueSampling = false)
    {
        _placements?.Clear();
        _runId = runId;
        ResetLogistics(continueSampling);
        ResetMaterialBodies?.Invoke();
        _ordinal = 0;
        _fixedOkCycles = _fixedNgCycles = 0;
        _fixedCounted.Clear();
        _exits.Clear();
        foreach (var slot in _slots.Values)
        {
            slot.Piece = null;
            slot.FedCount = 0;
        }
        foreach (var results in _unitResults.Values) results.Clear();
        foreach (var cameras in _unitStartedCameras.Values) cameras.Clear();
        foreach (var cameras in _unitUnjudgedNg.Values) cameras.Clear();
        _generatedVisionGroups.Clear();
        _generatedVisionReadScope = null;
    }

    internal virtual void ResetLogistics(bool continueSampling) { }

    public virtual void CancelTransfers() { }

    public SequenceUnitOperationResult Execute(UnitOperationStep step, TimeSpan elapsed)
    {
        if (!_slots.TryGetValue(step.UnitId, out var slot)) return SequenceUnitOperationResult.Failure("Owning unit does not exist.");
        if (!Enabled && step.Action != SequenceStepAction.EjectUnitWorkpiece)
            return SequenceUnitOperationResult.Failure("Enable material flow before feeding, receiving or transferring.");
        switch (step.Action)
        {
            case SequenceStepAction.FeedUnitWorkpiece:
                var feed = Feed(step, slot);
                if (feed.IsComplete && slot.Piece is { ImageInspections: null } fed && _managedImageCameras is { } cameras)
                    fed.ImageInspections = new ProductImageInspectionPath(cameras);
                return feed;
            case SequenceStepAction.ReceiveUnitWorkpiece:
                return Receive(step, slot, elapsed);
            case SequenceStepAction.TransferUnitWorkpiece:
                slot.Piece?.ImageInspections?.EndUnitVisit(step.UnitId);
                return Send(step, slot, elapsed);
            case SequenceStepAction.EjectUnitWorkpiece:
                if (slot.Piece is { } ejected && IsDroppedProduct?.Invoke(step.UnitId, ejected.Id) == true)
                    return SequenceUnitOperationResult.Failure("The product was dropped before reaching the exit.");
                return Eject(step, slot, elapsed);
            default:
                return SequenceUnitOperationResult.Failure("Unsupported material operation.");
        }
    }

    internal virtual SequenceUnitOperationResult Feed(UnitOperationStep step, Slot slot)
    {
        var inlets = _feedInlets.GetValueOrDefault(step.UnitId);
        if (inlets?.Any(position => position.Slots is { } slots && (position.Id == step.FeedPositionId && step.FeedPositionId is not null
                || step.FeedPositionId is null && slots.Kind is not MaterialSlotKind.Buffer)) == true
            || step.FeedPositionId is not null && inlets is { Length: > 1 })
            return SequenceUnitOperationResult.Failure("Positioned material feed requires the Material Handling module.");
        if (step.FeedPositionId is { } inletId && !(inlets?.Any(position => position.Id == inletId) == true))
            return SequenceUnitOperationResult.Failure("Named feed position does not belong to this unit.");
        if (slot.Piece is not null) return SequenceUnitOperationResult.Waiting();
        bool singleSupply = _configuration.SingleSupplyUnitIds?.Contains(step.UnitId) == true && RequestedFeedCount is null;
        if (singleSupply && slot.FedCount > 0 || SupplyExhausted) return SequenceUnitOperationResult.SupplyFinished();
        return CompleteFeed(step.UnitId, slot, new Piece(NextProductId, Ordinal + 1));
    }

    internal SequenceUnitOperationResult CompleteFeed(string unitId, Slot slot, Piece piece)
    {
        _ordinal++;
        slot.FedCount++;
        slot.Piece = piece;
        ClearStartedCameras(unitId);
        _successfulFeedCount++;
        return SequenceUnitOperationResult.Complete();
    }

    internal void ClearStartedCameras(string unitId) => _unitStartedCameras[unitId].Clear();

    internal virtual SequenceUnitOperationResult Receive(UnitOperationStep step, Slot slot, TimeSpan elapsed) =>
        SequenceUnitOperationResult.Failure("Receiving material requires the Material Handling module.");

    internal virtual SequenceUnitOperationResult Send(UnitOperationStep step, Slot slot, TimeSpan elapsed) =>
        SequenceUnitOperationResult.Failure("Transferring material requires the Material Handling module.");

    public virtual void NotePusherExtend(string unitId, string signalId) { }

    public bool BeginCapture(string unitId, string cameraId, out string? instanceId) => BeginCapture(unitId, cameraId, out instanceId, out _);

    public bool BeginCapture(string unitId, string cameraId, out string? instanceId, out bool ngSample)
    {
        if (UsesIndependentFeed && !UnitCameraIds(unitId).Contains(cameraId))
        {
            instanceId = null;
            ngSample = false;
            return false;
        }
        ngSample = SelectCaptureSample(unitId, cameraId);
        instanceId = InstanceId(unitId);
        if (!_unitResults.TryGetValue(unitId, out var results) || Enabled && instanceId is null) return false;
        _fixedCounted.Remove(unitId);
        _unitStartedCameras[unitId].Add(cameraId);
        results.Remove(cameraId);
        _slots[unitId].Piece?.Results.Remove(cameraId);
        return true;
    }

    // ReadInspection과 같은 규칙: 그 유닛의 촬영 대상 카메라(순서대로, 중복 없음), 비어 있으면 전체 필수 카메라.
    internal IReadOnlyList<string> UnitCameraIds(string unitId) =>
        UsesIndependentFeed
            ? _configuration.InspectionCameraIds.GetValueOrDefault(unitId) ?? []
            : _configuration.InspectionCameraIds.GetValueOrDefault(unitId) is { Count: > 0 } ids ? ids : _requiredCameras;

    internal virtual bool SelectCaptureSample(string unitId, string cameraId) => false;

    internal void SetGeneratedVisionReadScope(string unitId, WaitVisionResultStep? step)
    {
        _generatedVisionReadScope = step is null ? null : (unitId, step.CameraId, step.GeneratedVisionAggregation);
    }

    public void RecordInspection(string unitId, string cameraId, string? instanceId, SequenceVisionResultState state) =>
        TryRecordInspection(unitId, cameraId, instanceId, state);

    internal bool TryRecordInspection(string unitId, string cameraId, string? instanceId, SequenceVisionResultState state)
    {
        if (state is not (SequenceVisionResultState.Passed or SequenceVisionResultState.Failed)) return false;
        if (!_unitResults.TryGetValue(unitId, out var results)) return false;
        var piece = _slots[unitId].Piece;
        if (Enabled && (piece is null || piece.Id != instanceId)) return false;
        if (UsesIndependentFeed && !UnitCameraIds(unitId).Contains(cameraId)) return false;
        _unitStartedCameras[unitId].Add(cameraId);
        bool passed = state == SequenceVisionResultState.Passed;
        // 손으로 나열한 촬영 스텝(묶음 표시 없음)도 같은 제품을 같은 카메라로 여러 번 찍으면 하나라도 NG면 NG다.
        // BeginCapture가 새 촬영 전에 결과를 지우므로 앞 촬영의 NG는 UnjudgedNg에 따로 남겨 이어 붙인다.
        var unjudgedNg = piece?.UnjudgedNg ?? _unitUnjudgedNg[unitId];
        if (_generatedVisionReadScope is { } scope && scope.UnitId == unitId && scope.CameraId == cameraId
            && scope.Mode != GeneratedVisionAggregation.None)
        {
            var key = (unitId, cameraId);
            if (scope.Mode != GeneratedVisionAggregation.Start && _generatedVisionGroups.TryGetValue(key, out var group)
                && group.InstanceId == instanceId)
                passed &= group.Passed;
            // 자동 생성한 여러 위치 촬영의 첫 위치는 새 묶음이다(기존 규칙 그대로).
            if (scope.Mode == GeneratedVisionAggregation.Start) unjudgedNg.Remove(cameraId);
            if (scope.Mode == GeneratedVisionAggregation.Finish) _generatedVisionGroups.Remove(key);
            else _generatedVisionGroups[key] = (instanceId, passed);
        }
        if (unjudgedNg.Contains(cameraId)) passed = false;
        else if (!passed) unjudgedNg.Add(cameraId);
        results[cameraId] = passed;
        if (piece is not null) piece.Results[cameraId] = passed;
        return true;
    }

    /// <summary>
    /// 판정 대기 스텝이 NG 결과로 자기 NG 경로(FailureStepId)로 갈라졌을 때 그 카메라의 미판정 NG를 비운다.
    /// 이 분기는 ReadInspection을 거치지 않으므로 여기서 비우지 않으면 NG 경로의 재촬영이 OK여도 NG로 기록된다.
    /// 결과(results)는 그대로 두므로 재촬영 없이 배출하면 NG로 나간다.
    /// </summary>
    internal void ConsumeVisionFailureBranch(string unitId, string cameraId)
    {
        if (!_slots.TryGetValue(unitId, out var slot)) return;
        (Enabled ? slot.Piece?.UnjudgedNg : _unitUnjudgedNg[unitId])?.Remove(cameraId);
    }

    public SequenceVisionResultReadResult ReadInspection(string unitId) => ReadInspection(unitId, branchOnly: false);

    /// <summary>중간 분기는 이번 제품에서 이 유닛이 시작한 필수 촬영만 소비한다. 최종 판정의 전체 필수 촬영 계약은 유지한다.</summary>
    public SequenceVisionResultReadResult ReadBranchInspection(string unitId) => ReadInspection(unitId, branchOnly: true);

    private SequenceVisionResultReadResult ReadInspection(string unitId, bool branchOnly)
    {
        if (!_slots.ContainsKey(unitId)) return SequenceVisionResultReadResult.Failure(SequenceContextErrorCode.TargetNotFound, "Unit does not exist.");
        var results = Enabled ? _slots[unitId].Piece?.Results : _unitResults[unitId];
        var imagePath = ImageInspectionPath(unitId);
        var required = _configuration.InspectionCameraIds.GetValueOrDefault(unitId) ?? [];
        bool lineScope = required.Count == 0 && !UsesIndependentFeed;
        if (lineScope) required = _requiredCameras;
        bool completeScope = true;
        // 카메라 없는 하류 분류 유닛은 같은 제품이 앞 유닛에서 받은 전체 결과를 그대로 소비한다.
        bool shuttle = IsShuttleUnit(unitId);
        if (branchOnly && !lineScope && !shuttle)
        {
            var started = _unitStartedCameras[unitId];
            var branchRequired = required.Where(started.Contains).ToArray();
            completeScope = branchRequired.Length == required.Count;
            required = branchRequired;
        }
        if (imagePath is not null) required = required.Where(id => !imagePath.Manages(id)).ToArray();
        if (results is null || imagePath?.HasPending == true || (required.Count == 0 && imagePath?.CompletedCount is null or 0)
            || required.Any(id => !results.ContainsKey(id)))
            return SequenceVisionResultReadResult.Success(SequenceVisionResultState.NotTriggered);
        var state = imagePath?.HasNg == true || required.Any(id => !results[id]) ? SequenceVisionResultState.Failed : SequenceVisionResultState.Passed;
        // 분기가 읽은 판정은 소비된 것으로 본다. 그 뒤에 같은 카메라로 다시 찍는 것은 분기 경로의 재검사라 앞 NG를 이어 붙이지 않는다.
        // 결과(results)는 그대로 두므로 재검사 없이 배출하면 분기가 읽은 판정대로 나간다.
        (Enabled ? _slots[unitId].Piece?.UnjudgedNg : _unitUnjudgedNg[unitId])?.ExceptWith(required);
        if (!Enabled && completeScope && !_fixedCounted.ContainsKey(unitId))
        {
            if (state == SequenceVisionResultState.Passed) { _fixedOkCycles++; _fixedCounted[unitId] = "OK"; }
            else { _fixedNgCycles++; _fixedCounted[unitId] = "NG"; }
        }
        return SequenceVisionResultReadResult.Success(state);
    }

    public IReadOnlyList<UnitMaterialSlotSnapshot> CaptureSlots() => _slots.Select(pair =>
    {
        var slot = pair.Value;
        var piece = slot.Piece;
        var required = ExitCameras(pair.Key, piece?.ImageInspections);
        var placement = piece is not null ? Placement(piece.Id) : default;
        string? verdict = piece is null || piece.Results.Count == 0 || required.Any(id => !piece.Results.ContainsKey(id))
            ? null : (required.Count == 0 ? piece.Results.Values.Any(passed => !passed) : required.Any(id => !piece.Results[id])) ? "NG" : "OK";
        int inspectionCount = piece?.Results.Count ?? 0;
        int requiredCount = required.Count;
        if (piece?.ImageInspections is { } imagePath)
        {
            inspectionCount = required.Count(piece.Results.ContainsKey) + imagePath.CompletedCount;
            requiredCount += imagePath.RequiredCount;
            verdict = inspectionCount == 0 || imagePath.HasPending || required.Any(id => !piece.Results.ContainsKey(id))
                ? null : imagePath.HasNg || required.Any(id => !piece.Results[id]) ? "NG" : "OK";
        }
        var transport = CaptureTransport(pair.Key, slot);
        return new UnitMaterialSlotSnapshot(pair.Key, piece?.Id, transport.State, transport.Destination,
            transport.Progress, verdict, inspectionCount, requiredCount, _configuration.WorkpieceName,
            NgSample: piece?.NgSample ?? false, Yaw: placement.Rotation)
        {
            Footprint = _configuration.Footprints?.GetValueOrDefault(pair.Key),
            PlacementX = placement.X,
            PlacementY = placement.Y,
            TransferStartX = transport.StartX,
            TransferStartY = transport.StartY
        };
    }).ToArray();

    internal virtual (string State, string? Destination, double Progress, double? StartX, double? StartY) CaptureTransport(string unitId, Slot slot) =>
        (slot.Piece is not null ? "Occupied" : "Empty", null, 0, null, null);

    internal virtual ImmutableArray<string> CaptureQueuedInstanceIds(string unitId) => [];

    public virtual SequenceUnitOperationResult ResolveMaterialPosition(string id, out double x, out double y, out double axisPosition)
    {
        x = y = axisPosition = 0;
        return SequenceUnitOperationResult.Failure("Positioned material requires the Material Handling module.");
    }

    internal virtual (double X, double Y)? ResolveRobotMaterialPosition(string id, string? unitId = null) => null;
    public virtual IReadOnlyList<MaterialPositionSnapshot> CaptureMaterialPositions() => [];
    internal virtual bool CanReleaseAt(string positionId, string? unitId, double x, double y) => true;
    internal virtual bool CanPickBufferHead(string positionId, string? unitId, string instanceId) => false;
    internal virtual void NoteMaterialPickup(string unitId, string instanceId, string robotId) { }

    internal readonly record struct ExitPlacement(string? PusherId, (int Row, int Column)? Cell, Action? RecordOccupancy);

    internal virtual SequenceUnitOperationResult PrepareExit(UnitOperationStep step, Slot slot, string? routeVerdict,
        (double X, double Y, double Rotation) placement, ref UnitMaterialPositionConfiguration? exit, out ExitPlacement destination)
    {
        destination = default;
        if (exit?.Slots is not null)
            return SequenceUnitOperationResult.Failure("Positioned material exit requires the Material Handling module.");
        return SequenceUnitOperationResult.Complete();
    }

    private bool HasRequiredExitResults(string unitId, IReadOnlyList<string> required, IReadOnlyDictionary<string, bool> results, out bool hasNg)
    {
        hasNg = required.Any(id => results.TryGetValue(id, out var passed) && !passed);
        return required.All(results.ContainsKey) || hasNg && !IsShuttleUnit(unitId);
    }

    // 먼저 실패한 검사에서 NG 경로로 분기하면 뒤의 검사는 실행하지 않을 수 있다.
    // 배출에서 인정하는 현재 제품의 실제 실패만 읽고, 대기 중인 다른 카메라의 결과는 채우지 않는다.
    internal bool HasConfirmedExitNg(string unitId, string instanceId)
    {
        if (!Enabled || !_slots.TryGetValue(unitId, out var slot) || slot.Piece is not { } piece || piece.Id != instanceId) return false;
        if (piece.ImageInspections is { } imagePath)
        {
            var otherCameras = ExitCameras(unitId, imagePath);
            return !imagePath.HasPending && otherCameras.All(piece.Results.ContainsKey)
                && (imagePath.HasNg || otherCameras.Any(id => !piece.Results[id]));
        }
        var required = UsesIndependentFeed ? UnitCameraIds(unitId) : _requiredCameras;
        return HasRequiredExitResults(unitId, required, piece.Results, out bool hasNg) && hasNg
            && _configuration.InspectionCameraIds.TryGetValue(unitId, out var cameras)
            && cameras.Any(id => piece.Results.TryGetValue(id, out var passed) && !passed);
    }

    private IReadOnlyList<string> ExitCameras(string unitId, ProductImageInspectionPath? imagePath)
    {
        var required = UsesIndependentFeed ? UnitCameraIds(unitId) : _requiredCameras;
        return imagePath is null ? required : required.Where(id => !imagePath.Manages(id)).ToArray();
    }

    private SequenceUnitOperationResult Eject(UnitOperationStep step, Slot slot, TimeSpan elapsed)
    {
        var placement = slot.Piece is { } seated ? Placement(seated.Id) : default;
        var results = Enabled ? slot.Piece?.Results : _unitResults[step.UnitId];
        if (Enabled && slot.Piece is null) return SequenceUnitOperationResult.Failure("배출할 이번 제품이 없습니다");
        var imagePath = slot.Piece?.ImageInspections;
        IReadOnlyList<string> required = Enabled || UsesIndependentFeed ? ExitCameras(step.UnitId, imagePath)
            : _configuration.InspectionCameraIds.GetValueOrDefault(step.UnitId) ?? [];
        if (results is null) return SequenceUnitOperationResult.Failure(IncompleteInspectionEjectMessage);
        bool uninspected = step.Route == "uninspected";
        bool hasNg;
        if (imagePath is not null)
        {
            if (imagePath.HasPending || !required.All(results.ContainsKey)
                || (!uninspected && imagePath.RequiredCount == 0 && required.Count == 0))
                return SequenceUnitOperationResult.Failure(IncompleteInspectionEjectMessage);
            hasNg = imagePath.HasNg || required.Any(id => !results[id]);
        }
        else if (!HasRequiredExitResults(step.UnitId, required, results, out hasNg))
            return SequenceUnitOperationResult.Failure(IncompleteInspectionEjectMessage);
        if (uninspected && (!Enabled || slot.Piece is null || required.Count != 0 || results.Count != 0 || step.ExitId is null))
            return SequenceUnitOperationResult.Failure("Uninspected ejection requires a fed product with no camera results or required cameras and a named COMMON exit.");
        // An uninspected line can still use its existing OK exit. This value selects a route only.
        string? routeVerdict = UsesIndependentFeed && required.Count == 0 && imagePath?.RequiredCount is null or 0 ? null : hasNg ? "NG" : "OK";
        if (!uninspected && step.Route != "auto" && step.Route != routeVerdict)
            return SequenceUnitOperationResult.Failure("선택한 배출 경로가 제품 판정과 다릅니다");
        UnitMaterialPositionConfiguration? exit = null;
        if (step.ExitId is not null)
        {
            exit = _configuration.Positions?.FirstOrDefault(position => position.IsExit && position.UnitId == step.UnitId && position.Id == step.ExitId);
            if (exit is null) return SequenceUnitOperationResult.Failure("선택한 배출 위치가 이 유닛에 설정돼 있지 않습니다");
            if (uninspected && exit.Route != "COMMON")
                return SequenceUnitOperationResult.Failure("Uninspected ejection requires a named COMMON exit.");
            if (exit.Route is not ("auto" or "COMMON") && exit.Route != routeVerdict)
                return SequenceUnitOperationResult.Failure("선택한 배출 위치의 경로가 제품 판정과 다릅니다");
        }
        if (elapsed < step.Duration) return SequenceUnitOperationResult.Waiting();
        if (step.ExitId is null)
            exit = _configuration.Positions?.FirstOrDefault(position => position.IsExit && position.UnitId == step.UnitId && position.Route == routeVerdict)
                ?? _configuration.Positions?.FirstOrDefault(position => position.IsExit && position.UnitId == step.UnitId && position.Route is "auto" or "COMMON");
        var prepared = PrepareExit(step, slot, routeVerdict, placement, ref exit, out var destination);
        if (!prepared.IsComplete) return prepared;

        // shortcut: 제품 중심 X(+편차)가 배출 영역 밖이면 실패, Y축은 비교하지 않는다(필요하면 Y까지 넓힌다).
        if (Enabled && exit is { Width: > 0 } && slot.Piece is { } ejected && PiecePose?.Invoke(step.UnitId, ejected.Id) is { } pose)
        {
            double lo = exit.X - exit.Width / 2, hi = exit.X + exit.Width / 2, productX = pose.X + CaptureOffsetX + placement.X;
            if (productX < lo || productX > hi)
                return OutsideExit(ejected.Id, exit, productX, pose.Y + CaptureOffsetY + placement.Y,
                    string.Create(CultureInfo.InvariantCulture, $"{exit.Name} 배출 영역에 제품이 없습니다 (제품 X {productX:0.#} mm, 영역 X {lo:0.#}~{hi:0.#} mm)"));
        }
        // 고정 지그 배출은 제품으로 따로 세므로 사이클 합계에서는 빼고, 같은 묶음이 다시 세지지 않게 표식을 남긴다.
        if (!Enabled)
        {
            if (_fixedCounted.Remove(step.UnitId, out var counted)) { if (counted == "OK") _fixedOkCycles--; else if (counted == "NG") _fixedNgCycles--; }
            _fixedCounted[step.UnitId] = "EJECTED";
        }
        if (slot.Piece is { } departed) _placements?.Remove(departed.Id);
        string? verdict = results.Count == 0 ? null
            : (imagePath is null && required.Count == 0 ? results.Values.Any(passed => !passed) : hasNg) ? "NG" : "OK";
        _exits.Add(new UnitMaterialExitSnapshot(slot.Piece?.Id ?? $"{_runId}/cycle{++_ordinal:000}", step.UnitId,
            verdict, exit?.Name ?? (routeVerdict == "NG" ? _configuration.NgRoute : _configuration.OkRoute), slot.Piece?.NgSample ?? false, exit?.Id, destination.PusherId)
        {
            SourcePositionId = slot.Piece?.SourcePositionId,
            SourceRow = slot.Piece?.SourceRow,
            SourceColumn = slot.Piece?.SourceColumn,
            SourceSlot = slot.Piece?.SourcePositionId is null ? null : slot.Piece.SourceOrdinal + 1,
            DestinationRow = destination.Cell?.Row + 1,
            DestinationColumn = destination.Cell?.Column + 1
        });
        destination.RecordOccupancy?.Invoke();
        slot.Piece = null;
        _unitStartedCameras[step.UnitId].Clear();
        if (!Enabled) { _unitResults[step.UnitId].Clear(); _unitUnjudgedNg[step.UnitId].Clear(); }
        return SequenceUnitOperationResult.Complete();
    }

    internal static SequenceUnitOperationResult OutsideExit(string productId, UnitMaterialPositionConfiguration exit, double x, double y, string detail) =>
        new(false, false, new SequenceContextError(SequenceContextErrorCode.Rejected, detail)
        {
            ExitZone = new(productId, exit.Id, exit.Name, x, y, exit.X, exit.Y, exit.Width, exit.Height)
        });

    internal class Slot
    {
        public int FedCount;
        public Piece? Piece;
    }

    internal class Piece(string id, int feedOrdinal, bool ngSample = false, bool ngByOverride = false, int ngOrdinal = 0)
    {
        internal ProductImageInspectionPath? ImageInspections;
        public string? SourcePositionId;
        public int SourceOrdinal;
        public int? SourceRow;
        public int? SourceColumn;
        public string? SampleCameraId;
        public string Id { get; } = id;
        public int FeedOrdinal { get; } = feedOrdinal;
        /// <summary>NG 샘플 순번(1부터, NG 샘플이 아니면 0).</summary>
        public int NgOrdinal { get; } = ngOrdinal;
        public bool NgSample { get; } = ngSample;
        public bool NgByOverride { get; } = ngByOverride;
        public Dictionary<string, bool> Results { get; } = new(StringComparer.Ordinal);
        /// <summary>이 제품에서 NG가 나왔지만 아직 분기가 읽지 않은 카메라. 같은 카메라의 다음 촬영 결과에 NG를 이어 붙인다.</summary>
        public HashSet<string> UnjudgedNg { get; } = new(StringComparer.Ordinal);
    }
}
