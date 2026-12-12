using System.Collections.Immutable;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Modules.MaterialHandling.MaterialFlow;

internal sealed class AdvancedMaterialFlowRuntime : UnitMaterialFlowRuntime
{
    private readonly Dictionary<string, AdvancedSlot> _slots;
    private readonly Dictionary<string, PositionState> _positions;
    private readonly List<MaterialHandoffSnapshot> _handoffs = [];
    private readonly Dictionary<string, UnitMaterialPusherConfiguration> _pushedThisCycle = new(StringComparer.Ordinal);
    private readonly string[] _lineCameraIds;
    private int _sampleOrdinalBase;
    private int _ngOrdinal;
    private bool _ngSampleForced;
    private string? _ngSampleCameraId;

    internal AdvancedMaterialFlowRuntime(UnitMaterialFlowConfiguration configuration) : base(configuration, static () => new AdvancedSlot())
    {
        if ((configuration.Positions ?? []).Select(position => position.Slots?.Validate()).FirstOrDefault(error => error is not null) is { } invalidPosition)
            throw new ArgumentException(invalidPosition, nameof(configuration));
        _positions = (configuration.Positions ?? []).Where(position => position.Id is not null && position.Slots is not null)
            .ToDictionary(position => position.Id!, position => new PositionState(position), StringComparer.Ordinal);
        _slots = Slots.ToDictionary(pair => pair.Key, pair => (AdvancedSlot)pair.Value, StringComparer.Ordinal);
        _lineCameraIds = configuration.UnitIds.SelectMany(id => configuration.InspectionCameraIds.GetValueOrDefault(id) ?? [])
            .Concat(RequiredCameras).Distinct(StringComparer.Ordinal).ToArray();
    }

    public override IReadOnlyList<MaterialHandoffSnapshot> Handoffs => _handoffs.ToArray();
    public override bool HasInFlight => _positions.Values.Any(position => position.Buffer.Count > 0)
        || _slots.Values.Any(slot => slot.Piece is not null || slot.RetainedOnBelt.Count != 0 || slot.Motion is not null || slot.Queue.Count > 0);

    internal override int? IndependentFeedBudget => Enabled && Configuration.IndependentFeed ? TotalFeedCount : null;
    internal override int? SupplyTargetCount => Configuration.IndependentFeed ? checked(TotalFeedCount * _slots.Count) : TotalFeedCount;
    internal override bool UsesIndependentFeed => Configuration.IndependentFeed;
    internal override bool IsShuttleUnit(string unitId) =>
        _positions.Values.Any(position => position.Configuration.UnitId == unitId && position.Definition.Kind == MaterialSlotKind.Shuttle);

    internal override int? TotalFeedCount
    {
        get
        {
            var finiteSources = _positions.Values.Where(position => !position.Configuration.IsExit && position.Definition.Kind != MaterialSlotKind.Buffer).ToArray();
            return finiteSources.Length == 0 ? base.TotalFeedCount : Math.Min(RequestedFeedCount ?? int.MaxValue, finiteSources.Sum(position => position.Definition.InitialCount));
        }
    }

    internal override (string State, string? Destination, double Progress, double? StartX, double? StartY) CaptureTransport(string unitId, Slot slot)
    {
        var motion = ((AdvancedSlot)slot).Motion;
        return motion is null ? base.CaptureTransport(unitId, slot) :
            ("Moving", motion.DestinationUnitId, motion.Progress, motion.StartPose?.X, motion.StartPose?.Y);
    }

    internal override void ResetLogistics(bool continueSampling)
    {
        _sampleOrdinalBase = continueSampling ? _sampleOrdinalBase + Ordinal : 0;
        if (!continueSampling) _ngOrdinal = 0;
        _handoffs.Clear();
        foreach (var position in _positions.Values) position.Reset();
        _pushedThisCycle.Clear();
        foreach (var slot in _slots.Values)
        {
            slot.SampleOrdinalBase = continueSampling ? slot.SampleOrdinalBase + slot.FedCount : 0;
            slot.Motion = null;
            slot.Queue.Clear();
            slot.Acknowledgements?.Clear();
            slot.BudgetStopInlet = null;
            slot.BudgetStopStepId = null;
            slot.LastInletId = null;
            slot.RetainedOnBelt.Clear();
        }
        ClearRetainedFeedBodies?.Invoke();
    }

    public override void CancelTransfers()
    {
        foreach (var slot in _slots.Values)
        {
            slot.Motion = null;
            slot.Acknowledgements?.Clear();
        }
    }

    // Only a later named feed that itself ended on its quota may retain that unit's products.
    internal override bool CanCompleteAtNamedFeedLimit(string? completingUnit, string? completingStep) =>
        completingUnit is not null && completingStep is not null && _slots.TryGetValue(completingUnit, out var finishing)
        && finishing.BudgetStopStepId == completingStep && finishing.BudgetStopInlet is { } inlet && _slots.All(pair =>
        {
            var slot = pair.Value;
            if (slot.Motion is not null || slot.Queue.Count != 0) return false;
            if (slot.Piece is null && slot.RetainedOnBelt.Count == 0) return true;
            return pair.Key == completingUnit && slot.Piece is { } active
                && OnNamedFeedBelt?.Invoke(pair.Key, active.Id, inlet.ConveyorId) == true
                && slot.RetainedOnBelt.All(id => OnNamedFeedBelt(pair.Key, id, inlet.ConveyorId));
        });

    /// <summary>고정 지그 유닛 시퀀스의 이번 실행 사이클 수. 사이클마다 1개를 투입하므로 투입 수와 같다.
    /// 컴파일 때 반복 수는 레시피 투입 수라, 이번 실행 투입 수(조건 일괄 실행 등)가 더 크면 이 값이 없을 때 앞 사이클에서 끝난다.</summary>
    internal override int? FixedJigCycleBudget(string unitId)
    {
        if (!Enabled || Configuration.IndependentFeed) return null;
        bool finitePosition = _positions.Values.Any(position => !position.Configuration.IsExit
            && (position.Configuration.UnitId == unitId && position.Definition.Kind != MaterialSlotKind.Buffer
                || position.Definition.Kind == MaterialSlotKind.Buffer && position.Definition.ReceivingUnitId == unitId));
        if (finitePosition) return TotalFeedCount is { } count ? Math.Max(1, count) : null;
        return base.FixedJigCycleBudget(unitId);
    }

    /// <summary>이번 실행에만 투입 제품을 모두 NG 샘플로 만든다(cameraId가 있으면 그 카메라 촬영에서만 NG). Reset(runId)에서는 유지되고 엔진 초기화에서 해제된다.</summary>
    public override void SetNgSampleOverride(bool force, string? cameraId)
    {
        _ngSampleForced = force;
        _ngSampleCameraId = force ? cameraId : null;
    }

    internal override string? PendingHandoffProduct(string unitId, string? stepId)
    {
        if (_slots.GetValueOrDefault(unitId)?.Acknowledgements is not { Count: > 0 } pending) return null;
        foreach (var entry in pending)
            if (entry.Key.Id == stepId) return entry.Value.ProductId;
        return null;
    }

    internal override SequenceUnitOperationResult Feed(UnitOperationStep step, Slot productSlot)
    {
        var slot = (AdvancedSlot)productSlot;
        var inlets = FeedInlets.GetValueOrDefault(step.UnitId);
        var inlet = step.FeedPositionId is null ? null : inlets?.FirstOrDefault(p => p.Id == step.FeedPositionId);
        inlet ??= step.FeedPositionId is null ? inlets?.FirstOrDefault(position => position.Slots?.Kind is MaterialSlotKind.Tray or MaterialSlotKind.Magazine or MaterialSlotKind.Shuttle) : null;
        if (step.FeedPositionId is not null && inlet is null) return SequenceUnitOperationResult.Failure("Named feed position does not belong to this unit.");
        var indexedSource = inlet?.Id is { } inletId ? _positions.GetValueOrDefault(inletId) : null;
        bool namedBeltFeed = inlet is not null && inlet.Slots is null && inlets!.Length > 1;
        if (slot.Motion is not null || namedBeltFeed && slot.Queue.Count != 0 ||
            slot.Piece is not null && (!namedBeltFeed || slot.LastInletId is null))
            return SequenceUnitOperationResult.Waiting();
        if (Configuration.Pushers?.Any(pusher => pusher.UnitId == step.UnitId && pusher.ContactExitId is not null
            && pusher.RetractedChannelId is not null && !InputOn(pusher.RetractedChannelId)) == true) return SequenceUnitOperationResult.Waiting();
        if (indexedSource is not null)
        {
            var ready = ResolvePosition(indexedSource, out _, out _, out double target, forFeed: true);
            if (!ready.IsComplete) return ready;
            if (indexedSource.Definition.Kind == MaterialSlotKind.Buffer) return SequenceUnitOperationResult.Failure("버퍼에는 새 제품을 투입할 수 없습니다");
            if (indexedSource.Definition.Kind == MaterialSlotKind.Magazine
                && (ReadMaterialAxis?.Invoke(indexedSource.Definition.AxisId!) is not { } axis || Math.Abs(axis - target) > 0.01
                    || !InputOn(indexedSource.Definition.TransferInputId)))
                return SequenceUnitOperationResult.Waiting();
            if (indexedSource.Definition.Kind == MaterialSlotKind.Shuttle
                && (ReadMaterialAxis?.Invoke(indexedSource.Definition.AxisId!) is not { } home || Math.Abs(home - indexedSource.Definition.FirstHeight) > 0.01))
                return SequenceUnitOperationResult.Waiting();
        }
        bool singleSupply = indexedSource is null && Configuration.SingleSupplyUnitIds?.Contains(step.UnitId) == true && RequestedFeedCount is null;
        if (singleSupply && slot.FedCount > 0 || (Configuration.IndependentFeed ? slot.FedCount >= TotalFeedCount : SupplyExhausted))
        {
            if (namedBeltFeed && slot.FedCount >= TotalFeedCount && slot.LastInletId is not null && slot.LastInletId != inlet!.Id)
            {
                slot.BudgetStopInlet = inlet;
                slot.BudgetStopStepId = step.Id;
            }
            return SequenceUnitOperationResult.SupplyFinished();
        }
        var pieceId = NextProductId;
        if (namedBeltFeed)
        {
            var state = slot.Piece is not { } old || old.Results.Count == 0 ? WorkpieceInspectionState.Pending :
                old.Results.Values.All(value => value) ? WorkpieceInspectionState.Passed : WorkpieceInspectionState.Failed;
            var placement = PlaceNamedInlet?.Invoke(inlet!, slot.Piece?.Id, pieceId, state);
            if (placement == NamedInletPlacement.Occupied) return SequenceUnitOperationResult.Waiting();
            if (placement != NamedInletPlacement.Placed) return SequenceUnitOperationResult.Failure("Named feed requires a conveyor on this unit.");
            if (slot.Piece is not null) slot.RetainedOnBelt.Add(slot.Piece.Id);
        }
        slot.BudgetStopInlet = null;
        slot.BudgetStopStepId = null;
        slot.LastInletId = inlet?.Id ?? inlets?.FirstOrDefault()?.Id;
        int feedOrdinal = Configuration.IndependentFeed ? slot.SampleOrdinalBase + slot.FedCount + 1 : _sampleOrdinalBase + Ordinal + 1;
        int sampleOrdinal = Configuration.SampleByWholeRunOrdinal ? _sampleOrdinalBase + Ordinal + 1 : feedOrdinal;
        var isNg = _ngSampleForced || NgSamplePlan.IsNgSample(Configuration.NgSampleRule, sampleOrdinal);
        string? sampleCamera = indexedSource?.Definition.SampleCameraIds?.ElementAtOrDefault(indexedSource.Index);
        if (!_ngSampleForced && sampleCamera is not null) isNg = sampleCamera.Length != 0;
        if (Configuration.IndependentFeed)
        {
            var cameras = UnitCameraIds(step.UnitId);
            isNg &= cameras.Count != 0 && (!_ngSampleForced || _ngSampleCameraId is null || cameras.Contains(_ngSampleCameraId));
        }
        var piece = new AdvancedPiece(pieceId, Ordinal + 1, isNg, _ngSampleForced, isNg ? ++_ngOrdinal : 0);
        piece.SampleCameraId = sampleCamera;
        if (indexedSource is not null)
        {
            var (row, column) = indexedSource.Definition.Cell(indexedSource.Index);
            piece.SourcePositionId = inlet!.Id;
            piece.SourceOrdinal = indexedSource.Index;
            piece.SourceRow = row + 1;
            piece.SourceColumn = column + 1;
            indexedSource.Occupants[indexedSource.Index] = pieceId;
            indexedSource.ReservedInstanceId = pieceId;
            var (x, y, _) = PositionCoordinates(indexedSource);
            PlaceMaterialBody?.Invoke(step.UnitId, pieceId, x, y);
            if (indexedSource.Definition.Kind != MaterialSlotKind.Tray) ConsumeSource(indexedSource, pieceId);
        }
        return CompleteFeed(step.UnitId, slot, piece);
    }

    internal override SequenceUnitOperationResult Receive(UnitOperationStep step, Slot productSlot, TimeSpan elapsed)
    {
        var slot = (AdvancedSlot)productSlot;
        if (step.MaterialPositionId is not null) return ReceiveBuffer(step, slot, elapsed);
        if (Configuration.IndependentFeed) return SequenceUnitOperationResult.Failure("Independent units do not receive transferred products.");
        if (slot.Piece is not null) return SequenceUnitOperationResult.Waiting();
        if (slot.Queue.TryDequeue(out var received))
        {
            slot.Piece = received;
            slot.LastInletId = null;
            ClearStartedCameras(step.UnitId);
            AcknowledgeReceipt(received, elapsed);
            return SequenceUnitOperationResult.Complete();
        }
        // 앞 유닛 구성을 런타임이 모르므로, 자기 칸 · 대기열 밖에 제품이 남았거나 투입이 남았으면 앞이 도는 중으로 본다.
        return !SupplyExhausted || HasInFlight
            ? SequenceUnitOperationResult.Waiting() : SequenceUnitOperationResult.SupplyFinished();
    }

    internal override SequenceUnitOperationResult Send(UnitOperationStep step, Slot productSlot, TimeSpan elapsed)
    {
        var slot = (AdvancedSlot)productSlot;
        if (step.WaitForHandoffAcknowledgement && slot.Acknowledgements?.TryGetValue(step, out var pending) == true)
        {
            if (!pending.Delivered) return SequenceUnitOperationResult.Waiting();
            slot.Acknowledgements.Remove(step);
            return SequenceUnitOperationResult.Complete();
        }
        if (slot.Piece is { } outgoing && IsDroppedProduct?.Invoke(step.UnitId, outgoing.Id) == true)
            return SequenceUnitOperationResult.Waiting();
        if (step.MaterialPositionId is not null) return StoreBuffer(step, slot, elapsed);
        return Configuration.IndependentFeed
            ? SequenceUnitOperationResult.Failure("Independent units do not transfer products.")
            : Transfer(step, slot, elapsed);
    }

    /// <summary>R5ZJ3: 유닛 시퀀스가 푸셔 전진 명령을 쓰면 그 유닛의 다음 배출까지 푸셔가 전진한 것으로 기억한다.</summary>
    public override void NotePusherExtend(string unitId, string signalId)
    {
        var pusher = Configuration.Pushers?.FirstOrDefault(item => item.UnitId == unitId && item.ExtendChannelId == signalId);
        if (pusher is not null) _pushedThisCycle[unitId] = pusher;
    }

    internal override bool SelectCaptureSample(string unitId, string cameraId)
    {
        bool ngSample = _slots.TryGetValue(unitId, out var captured) && captured.Piece is { NgSample: true } piece
            && (piece.NgByOverride && _ngSampleCameraId is not null ? _ngSampleCameraId == cameraId
                : !piece.NgByOverride && piece.SampleCameraId is { } sample ? sample == "*" || sample == cameraId
                : NgSamplePlan.ShowsDefect(Configuration.NgCameraId, piece.NgOrdinal, NgSampleCameraIds(unitId), cameraId));
        // 흐름이 꺼진 고정 지그 제품은 Piece가 없어 "이번 실행 NG 샘플" 덮어쓰기가 여기서만 반영된다.
        if (!Enabled && _ngSampleForced) ngSample = _ngSampleCameraId is null || _ngSampleCameraId == cameraId;
        return ngSample;
    }

    // 레시피 NG 카메라가 고를 수 있는 카메라. 이송 라인의 제품은 하류 유닛 카메라까지 거치므로 라인 전체 카메라로 판정한다.
    // 유닛 목록만 넘기면 다른 유닛 카메라 id를 지워진 카메라(모든 카메라)로 읽는다. 독립 투입 유닛의 제품은 그 유닛 카메라만 거친다.
    private IReadOnlyList<string> NgSampleCameraIds(string unitId) =>
        Configuration.IndependentFeed ? UnitCameraIds(unitId) : _lineCameraIds;

    internal override ImmutableArray<string> CaptureQueuedInstanceIds(string unitId) =>
        _slots.TryGetValue(unitId, out var slot) && slot.Queue.Count != 0
            ? slot.Queue.Select(piece => piece.Id).ToImmutableArray()
            : [];

    public override SequenceUnitOperationResult ResolveMaterialPosition(string id, out double x, out double y, out double axisPosition)
    {
        x = y = axisPosition = 0;
        return _positions.TryGetValue(id, out var position)
            ? ResolvePosition(position, out x, out y, out axisPosition)
            : SequenceUnitOperationResult.Failure("선택한 재료 위치가 없습니다");
    }

    internal override (double X, double Y)? ResolveRobotMaterialPosition(string id, string? unitId = null)
    {
        if (_positions.TryGetValue(id, out var buffer) && buffer.Definition.Kind == MaterialSlotKind.Buffer)
        {
            int cell = buffer.Definition.ReceivingUnitId == unitId && buffer.Buffer.TryPeek(out var head) ? head.Cell : buffer.Index;
            var target = PositionCoordinates(buffer, cell);
            return (target.X, target.Y);
        }
        // The confirmed board has left its magazine slot, but remains at the pickup jig until this robot takes it.
        if (_positions.TryGetValue(id, out var position) && position.Definition.Kind == MaterialSlotKind.Magazine
            && _slots.GetValueOrDefault(position.Configuration.UnitId)?.Piece is { } current && current.SourcePositionId == id)
        {
            var pickup = PositionCoordinates(position, current.SourceOrdinal);
            return (pickup.X, pickup.Y);
        }
        return ResolveMaterialPosition(id, out double x, out double y, out _).IsComplete ? (x, y) : null;
    }

    public override IReadOnlyList<MaterialPositionSnapshot> CaptureMaterialPositions() => _positions.Select(pair =>
    {
        var position = pair.Value;
        var (x, y, z) = PositionCoordinates(position);
        var (row, column) = position.Definition.Cell(Math.Min(position.Index, position.Definition.Capacity - 1));
        bool isBuffer = position.Definition.Kind == MaterialSlotKind.Buffer;
        int remaining = isBuffer ? position.Definition.Capacity - position.Buffer.Count
            : position.Configuration.IsExit ? position.Occupants.Count(id => id is null) : Math.Max(0, position.Definition.InitialCount - position.Index);
        string state = isBuffer ? position.Buffer.Count == 0 ? "Empty" : remaining == 0 && position.Definition.Capacity > 1 ? "Full" : "Occupied"
            : position.Configuration.IsExit ? remaining == 0 ? "Full" : "Available" : remaining == 0 ? "Exhausted" : "Available";
        if (!position.Configuration.IsExit && position.Definition.Kind != MaterialSlotKind.Buffer && remaining > 0)
        {
            if (!InputOn(position.Definition.PresentInputId)) state = "MissingProduct";
            else if (!InputOn(position.Definition.RetractedInputId)) state = "WaitingRetraction";
            else if (position.Definition.Kind == MaterialSlotKind.Shuttle
                && (ReadMaterialAxis?.Invoke(position.Definition.AxisId!) is not { } home || Math.Abs(home - position.Definition.FirstHeight) > 0.01)) state = "WaitingHome";
        }
        return new MaterialPositionSnapshot(pair.Key, position.Configuration.Name, position.Index, position.Definition.Capacity,
            remaining, row + 1, column + 1, x, y, z, state, position.Occupants.ToArray())
        {
            UnitId = position.Configuration.UnitId,
            IsExit = position.Configuration.IsExit,
            Kind = position.Definition.Kind,
            NextPickCell = position.Buffer.TryPeek(out var head) ? head.Cell : null,
            RotationDegrees = isBuffer && position.Definition.Capacity > 1 ? position.Configuration.RotationDegrees : 0,
            Cells = Enumerable.Range(0, position.Definition.Capacity).Select(index =>
            {
                var cell = position.Definition.Cell(index);
                var coordinate = PositionCoordinates(position, index);
                var pose = isBuffer && position.Occupants[index] is { } instanceId ? PiecePose?.Invoke(position.Configuration.UnitId, instanceId) : null;
                return new MaterialCellSnapshot(cell.Row + 1, cell.Column + 1, pose?.X ?? coordinate.X, pose?.Y ?? coordinate.Y, position.Occupants[index]);
            }).ToArray()
        };
    }).ToArray();

    internal override bool CanReleaseAt(string positionId, string? unitId, double x, double y)
    {
        if (!_positions.TryGetValue(positionId, out var position)) return true;
        if (position.Definition.Kind != MaterialSlotKind.Buffer)
            return !position.Configuration.IsExit || position.Index < position.Definition.Capacity && position.Occupants[position.Index] is null;
        if (position.Definition.Capacity == 1) return position.Buffer.Count == 0;
        var target = PositionCoordinates(position);
        return position.Configuration.UnitId == unitId && position.Buffer.Count < position.Definition.Capacity
            && Math.Abs(x - target.X) < 0.01 && Math.Abs(y - target.Y) < 0.01;
    }

    internal override bool CanPickBufferHead(string positionId, string? unitId, string instanceId) =>
        _positions.TryGetValue(positionId, out var position) && position.Definition.ReceivingUnitId == unitId
        && position.Buffer.TryPeek(out var head) && head.Piece.Id == instanceId;

    internal override void NoteMaterialPickup(string unitId, string instanceId, string robotId)
    {
        if (_slots.GetValueOrDefault(unitId)?.Piece is not { } piece || piece.Id != instanceId || piece.SourcePositionId is not { } sourceId
            || !_positions.TryGetValue(sourceId, out var source) || source.Definition.Kind != MaterialSlotKind.Tray) return;
        ConsumeSource(source, instanceId);
    }

    private void ConsumeSource(PositionState source, string instanceId)
    {
        if (source.ReservedInstanceId != instanceId) return;
        source.Occupants[source.Index] = null;
        source.Index++;
        source.ReservedInstanceId = null;
        if (source.Definition.Kind is MaterialSlotKind.Magazine or MaterialSlotKind.Shuttle) source.RequireRetract = true;
    }

    private bool InputOn(string? inputId) => inputId is null || ReadMaterialInput?.Invoke(inputId) == true;

    private SequenceUnitOperationResult ResolvePosition(PositionState position, out double x, out double y, out double axisPosition, bool forFeed = false)
    {
        (x, y, axisPosition) = PositionCoordinates(position);
        if (position.Definition.Validate() is { } error) return SequenceUnitOperationResult.Failure(error);
        if (position.Definition.Kind == MaterialSlotKind.Buffer) return SequenceUnitOperationResult.Complete();
        if (position.Configuration.IsExit)
        {
            if (position.Definition.Kind == MaterialSlotKind.OperatorPickup) return SequenceUnitOperationResult.Complete();
            if (position.Index >= position.Definition.Capacity)
            {
                bool confirm = InputOn(position.Definition.ConfirmationInputId);
                if (position.Definition.ConfirmationInputId is not null && position.ClearArmed && confirm)
                {
                    position.Index = 0;
                    Array.Clear(position.Occupants);
                    position.ClearArmed = false;
                    (x, y, axisPosition) = PositionCoordinates(position);
                }
                else
                {
                    if (!confirm) position.ClearArmed = true;
                    return SequenceUnitOperationResult.Waiting();
                }
            }
            return SequenceUnitOperationResult.Complete();
        }
        if (position.Index >= position.Definition.InitialCount) return SequenceUnitOperationResult.SupplyFinished();
        if (position.RequireRetract)
        {
            if (!InputOn(position.Definition.RetractedInputId)) return SequenceUnitOperationResult.Waiting();
            position.RequireRetract = false;
        }
        if (!InputOn(position.Definition.PresentInputId)
            || (!forFeed || position.Definition.Kind != MaterialSlotKind.Magazine) && !InputOn(position.Definition.RetractedInputId)) return SequenceUnitOperationResult.Waiting();
        return SequenceUnitOperationResult.Complete();
    }

    private static (double X, double Y, double Axis) PositionCoordinates(PositionState position, int? ordinal = null)
    {
        var definition = position.Definition;
        int cell = Math.Min(ordinal ?? position.Index, definition.Capacity - 1);
        if (definition.Kind == MaterialSlotKind.Buffer)
        {
            var offset = definition.BufferCellOffset(cell, position.Configuration.RotationDegrees);
            return (position.Configuration.X + offset.X, position.Configuration.Y + offset.Y, definition.FirstHeight);
        }
        var (row, column) = definition.Cell(cell);
        double dx = definition.Kind == MaterialSlotKind.Tray ? column * definition.PitchX : 0;
        double dy = definition.Kind == MaterialSlotKind.Tray ? row * definition.PitchY : 0;
        double angle = position.Configuration.RotationDegrees * Math.PI / 180;
        return (position.Configuration.X + dx * Math.Cos(angle) - dy * Math.Sin(angle),
            position.Configuration.Y + dx * Math.Sin(angle) + dy * Math.Cos(angle), definition.FirstHeight
                + (definition.Kind == MaterialSlotKind.Magazine ? ordinal ?? position.Index : 0) * definition.SlotPitch);
    }

    private SequenceUnitOperationResult StoreBuffer(UnitOperationStep step, AdvancedSlot slot, TimeSpan elapsed)
    {
        if (Configuration.IndependentFeed || !_positions.TryGetValue(step.MaterialPositionId!, out var buffer) || buffer.Definition.Kind != MaterialSlotKind.Buffer
            || step.DestinationUnitId is null || !_slots.ContainsKey(step.DestinationUnitId)
            || buffer.Configuration.UnitId != step.UnitId || buffer.Definition.ReceivingUnitId != step.DestinationUnitId)
            return SequenceUnitOperationResult.Failure("버퍼의 보내는 유닛과 받는 유닛을 확인하세요");
        if (buffer.Buffer.Count == buffer.Definition.Capacity || slot.Piece is null) return SequenceUnitOperationResult.Waiting();
        int cell = buffer.Index;
        var (x, y, _) = PositionCoordinates(buffer, cell);
        if (StoreBufferBody?.Invoke(buffer.Configuration, slot.Piece.Id, x, y) != true) return SequenceUnitOperationResult.Waiting();
        buffer.Buffer.Enqueue((cell, slot.Piece));
        buffer.Occupants[cell] = slot.Piece.Id;
        buffer.Index = (cell + 1) % buffer.Definition.Capacity;
        _handoffs.Add(new(slot.Piece.Id, buffer.Configuration.Id!, step.UnitId, step.DestinationUnitId!, "Placed", MaterialSimulationTime?.Invoke() ?? elapsed)
            { Ordinal = _handoffs.Count + 1, RobotId = MaterialRobot?.Invoke(slot.Piece.Id) });
        var result = AwaitReceipt(step, slot);
        slot.Piece = null;
        return result;
    }

    private SequenceUnitOperationResult ReceiveBuffer(UnitOperationStep step, AdvancedSlot slot, TimeSpan elapsed)
    {
        if (Configuration.IndependentFeed || !_positions.TryGetValue(step.MaterialPositionId!, out var buffer) || buffer.Definition.Kind != MaterialSlotKind.Buffer
            || buffer.Definition.ReceivingUnitId != step.UnitId)
            return SequenceUnitOperationResult.Failure("버퍼를 받을 유닛을 확인하세요");
        if (slot.Piece is not null || slot.Queue.Count != 0 || slot.Motion is not null) return SequenceUnitOperationResult.Waiting();
        if (!buffer.Buffer.TryPeek(out var head)) return SupplyExhausted && !HasInFlight
            ? SequenceUnitOperationResult.SupplyFinished() : SequenceUnitOperationResult.Waiting();
        var piece = head.Piece;
        if (ReceiveBufferBody?.Invoke(buffer.Configuration, piece.Id, step.UnitId) != true) return SequenceUnitOperationResult.Waiting();
        slot.Piece = piece;
        buffer.Buffer.Dequeue();
        buffer.Occupants[head.Cell] = null;
        _handoffs.Add(new(piece.Id, buffer.Configuration.Id!, buffer.Configuration.UnitId, step.UnitId, "Picked", MaterialSimulationTime?.Invoke() ?? elapsed)
            { Ordinal = _handoffs.Count + 1, RobotId = MaterialRobot?.Invoke(piece.Id) });
        ClearStartedCameras(step.UnitId);
        AcknowledgeReceipt(piece, elapsed);
        return SequenceUnitOperationResult.Complete();
    }

    private SequenceUnitOperationResult Transfer(UnitOperationStep step, AdvancedSlot source, TimeSpan elapsed)
    {
        if (step.DestinationUnitId is null || step.DestinationUnitId == step.UnitId || !_slots.TryGetValue(step.DestinationUnitId, out var destination))
            return SequenceUnitOperationResult.Failure("Transfer destination is missing or identical to its source.");
        if (step.ConveyorId is null || Configuration.ConveyorUnitIds.GetValueOrDefault(step.ConveyorId) != step.UnitId)
            return SequenceUnitOperationResult.Failure("Transfer conveyor must belong to the source unit.");
        if (source.Piece is null) return SequenceUnitOperationResult.Waiting();
        if (source.Motion is null)
        {
            var pose = PiecePose?.Invoke(step.UnitId, source.Piece.Id);
            source.Motion = new Motion(step.Id, step.DestinationUnitId, elapsed,
                pose is { } origin && double.IsFinite(origin.X) && double.IsFinite(origin.Y) ? origin : null);
        }
        if (source.Motion.StepId != step.Id || source.Motion.DestinationUnitId != step.DestinationUnitId)
            return SequenceUnitOperationResult.Failure("Another transfer already owns the source slot.");
        source.Motion.Progress = step.Duration <= TimeSpan.Zero ? 1 : Math.Clamp((elapsed - source.Motion.StartElapsed).TotalSeconds / step.Duration.TotalSeconds, 0, 1);
        if (source.Motion.Progress < 1) return SequenceUnitOperationResult.Waiting();
        destination.Queue.Enqueue(source.Piece);
        var result = AwaitReceipt(step, source);
        source.Piece = null;
        source.Motion = null;
        return result;
    }

    private static SequenceUnitOperationResult AwaitReceipt(UnitOperationStep step, AdvancedSlot source)
    {
        if (!step.WaitForHandoffAcknowledgement) return SequenceUnitOperationResult.Complete();
        ((AdvancedPiece)source.Piece!).AcknowledgementSender = step;
        (source.Acknowledgements ??= new(ReferenceEqualityComparer.Instance)).Add(step, new(source.Piece.Id));
        return SequenceUnitOperationResult.Waiting();
    }

    private void AcknowledgeReceipt(Piece piece, TimeSpan elapsed)
    {
        if (piece is not AdvancedPiece { AcknowledgementSender: { } sender } advanced) return;
        advanced.AcknowledgementSender = null;
        if (_slots[sender.UnitId].Acknowledgements is not { } acknowledgements
            || !acknowledgements.TryGetValue(sender, out var pending) || pending.ProductId != piece.Id)
            return;

        if (sender.MaterialPositionId is null)
            _handoffs.Add(new(piece.Id, sender.ConveyorId!, sender.UnitId, sender.DestinationUnitId!, "Picked",
                MaterialSimulationTime?.Invoke() ?? elapsed) { Ordinal = _handoffs.Count + 1 });
        pending.Delivered = OmitHandoffAcknowledgement?.Invoke(sender, piece.Id) != true;
    }

    internal override SequenceUnitOperationResult PrepareExit(UnitOperationStep step, Slot slot, string? routeVerdict,
        (double X, double Y, double Rotation) placement, ref UnitMaterialPositionConfiguration? exit, out ExitPlacement destination)
    {
        destination = default;
        string? pusherId = null;
        PositionState? destinationPosition = exit?.Id is { } destinationId ? _positions.GetValueOrDefault(destinationId) : null;
        if (destinationPosition is not null && exit is not null)
        {
            var ready = ResolvePosition(destinationPosition, out double targetX, out double targetY, out _);
            if (!ready.IsComplete) return ready;
            exit = exit with { X = targetX, Y = targetY };
            if (slot.Piece is not { } outgoing || PiecePose?.Invoke(step.UnitId, outgoing.Id) is not { } placed
                || Math.Abs(placed.X - targetX) > exit.Width / 2 || Math.Abs(placed.Y - targetY) > exit.Height / 2)
                return SequenceUnitOperationResult.Waiting();
            if (destinationPosition.Definition.Kind == MaterialSlotKind.Tray && IsReleasedProduct?.Invoke(step.UnitId, outgoing.Id) != true)
                return SequenceUnitOperationResult.Waiting();
            if (destinationPosition.Definition.Kind == MaterialSlotKind.OperatorPickup)
            {
                if (destinationPosition.Definition.ConfirmationInputId is null) return SequenceUnitOperationResult.Failure("OK 반출 확인 입력을 선택하세요");
                if (destinationPosition.ConfirmationPieceId != outgoing.Id)
                {
                    destinationPosition.ConfirmationPieceId = outgoing.Id;
                    destinationPosition.ConfirmationArmed = !InputOn(destinationPosition.Definition.ConfirmationInputId);
                    return SequenceUnitOperationResult.Waiting();
                }
                bool confirmed = InputOn(destinationPosition.Definition.ConfirmationInputId);
                if (!confirmed) destinationPosition.ConfirmationArmed = true;
                if (!confirmed || !destinationPosition.ConfirmationArmed) return SequenceUnitOperationResult.Waiting();
            }
        }
        if (Configuration.IndependentFeed)
        {
            if (exit is null || routeVerdict is null && exit.Route != "COMMON" || slot.Piece is not { } local
                || PiecePose?.Invoke(step.UnitId, local.Id) is not { } localPose)
                return SequenceUnitOperationResult.Failure("Independent product has not reached its declared local exit.");
            double x = localPose.X + CaptureOffsetX + placement.X, y = localPose.Y + CaptureOffsetY + placement.Y;
            if (Math.Abs(x - exit.X) > exit.Width / 2 || Math.Abs(y - exit.Y) > exit.Height / 2)
                return OutsideExit(local.Id, exit, x, y, "Independent product has not reached its declared local exit.");
        }

        // R5ZJ3: 푸셔가 전진한 사이클에 NG 제품이 나가면 그 푸셔에 가장 가까운 NG 배출 위치로 센다(NG 배출 위치가 없으면 배출 스텝의 위치 그대로).
        var physicalPusher = routeVerdict == "NG" ? Configuration.Pushers?.FirstOrDefault(item =>
            item.UnitId == step.UnitId && item.ContactExitId is not null) : null;
        if (physicalPusher is { ContactExitId: { } contactExitId })
        {
            if (physicalPusher.DeviceId is not { } physicalDeviceId || exit is null || exit.Id != contactExitId || slot.Piece is not { } piece
                || HasPusherContact?.Invoke(step.UnitId, piece.Id, physicalDeviceId, contactExitId) != true
                || PiecePose?.Invoke(step.UnitId, piece.Id) is not { } contactPose
                || Math.Abs(contactPose.X + CaptureOffsetX + placement.X - exit.X) > exit.Width / 2
                || Math.Abs(contactPose.Y + CaptureOffsetY + placement.Y - exit.Y) > exit.Height / 2)
                return SequenceUnitOperationResult.Failure("The NG product has not reached the linked exit through physical pusher contact.");
            pusherId = physicalDeviceId;
            _pushedThisCycle.Remove(step.UnitId);
        }
        else if (_pushedThisCycle.Remove(step.UnitId, out var pusher) && routeVerdict == "NG")
        {
            if (pusher.DeclaredExitIds is { } declared)
            {
                if (exit?.Id is { } exitId && declared.Contains(exitId)) pusherId = pusher.DeviceId;
            }
            else if (!Configuration.IndependentFeed && Configuration.Positions?.Where(position => position.IsExit && position.UnitId == step.UnitId && position.Route == "NG")
                .OrderBy(position => (position.X - pusher.X) * (position.X - pusher.X) + (position.Y - pusher.Y) * (position.Y - pusher.Y)).FirstOrDefault() is { } nearest)
                { exit = nearest; pusherId = pusher.DeviceId; }
        }

        var cell = destinationPosition?.Definition.Cell(destinationPosition.Index);
        Action? recordOccupancy = destinationPosition?.Definition.Kind == MaterialSlotKind.Tray
            ? () => destinationPosition.Occupants[destinationPosition.Index++] = slot.Piece?.Id : null;
        destination = new(pusherId, cell, recordOccupancy);
        return SequenceUnitOperationResult.Complete();
    }

    private sealed class AdvancedSlot : Slot
    {
        // 독립 투입 유닛의 자동 반복 앞 사이클까지 투입 수(NG 샘플 순번용).
        public int SampleOrdinalBase;
        public string? LastInletId;
        public UnitMaterialPositionConfiguration? BudgetStopInlet;
        public string? BudgetStopStepId;
        public List<string> RetainedOnBelt { get; } = [];
        public Motion? Motion;
        public Queue<Piece> Queue { get; } = new();
        public Dictionary<UnitOperationStep, PendingAcknowledgement>? Acknowledgements;
    }

    private sealed class PendingAcknowledgement(string productId)
    {
        public string ProductId { get; } = productId;
        public bool Delivered { get; set; }
    }

    private sealed class PositionState(UnitMaterialPositionConfiguration configuration)
    {
        public UnitMaterialPositionConfiguration Configuration { get; } = configuration;
        public MaterialSlotDefinition Definition => Configuration.Slots!;
        public int Index;
        public string? ReservedInstanceId;
        public Queue<(int Cell, Piece Piece)> Buffer { get; } = new();
        public bool ClearArmed;
        public string? ConfirmationPieceId;
        public bool ConfirmationArmed;
        public bool RequireRetract;
        public string?[] Occupants { get; } = new string?[configuration.Slots!.Capacity];
        public void Reset()
        {
            Index = 0;
            ReservedInstanceId = null;
            Buffer.Clear();
            ClearArmed = ConfirmationArmed = false;
            ConfirmationPieceId = null;
            Array.Clear(Occupants);
            RequireRetract = false;
            if (Configuration.IsExit && Definition.Kind == MaterialSlotKind.Tray)
            {
                Index = Definition.InitialCount;
                for (int cell = 0; cell < Index; cell++) Occupants[cell] = "initial";
            }
        }
    }

    private sealed class AdvancedPiece(string id, int feedOrdinal, bool ngSample, bool ngByOverride, int ngOrdinal)
        : Piece(id, feedOrdinal, ngSample, ngByOverride, ngOrdinal)
    {
        public UnitOperationStep? AcknowledgementSender;
    }

    private sealed class Motion(string stepId, string destinationUnitId, TimeSpan startElapsed, (double X, double Y)? startPose)
    {
        public string StepId { get; } = stepId;
        public string DestinationUnitId { get; } = destinationUnitId;
        public TimeSpan StartElapsed { get; } = startElapsed;
        public (double X, double Y)? StartPose { get; } = startPose;
        public double Progress;
    }
}
