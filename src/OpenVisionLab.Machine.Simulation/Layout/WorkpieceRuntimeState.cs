namespace OpenVisionLab.Machine.Simulation.Layout;

internal readonly record struct ConveyorMaterialTravel(string ConveyorId, string ProductId, double EncoderBefore, double EncoderAfter);

internal readonly record struct ConveyorMaterialSlip(double StartMillimeters, double EndMillimeters, double Percent, string ConditionId)
{
    internal double Overlap(double from, double to) =>
        Math.Max(0, Math.Min(Math.Max(from, to), EndMillimeters) - Math.Max(Math.Min(from, to), StartMillimeters));

    internal double LostTravel(double from, double to) => Overlap(from, to) * (Percent / 100);
}

internal readonly record struct ConveyorMaterialSlipObservation(string ConveyorId, string ProductId, double EncoderMillimeters,
    double MaterialMillimeters, double SlipPercent, bool IsFinal, string ConditionId);

internal sealed class WorkpieceRuntimeState : LayoutComponentRuntimeState, IWorkpieceTransfer
{
    // Both distances are in the current belt's travel direction from this product's seating point.
    private double _encoderTravel;
    private double _materialTravel;
    private List<ConveyorMaterialSlip>? _slipZones;

    public WorkpieceRuntimeState(WorkpieceRuntimeConfiguration configuration)
        : base(configuration)
    {
        WorkpieceConfiguration = configuration;
        IsPresent = configuration.InitiallyPresent;
    }

    public WorkpieceRuntimeConfiguration WorkpieceConfiguration { get; }
    public bool IsPresent { get; private set; }
    public double CarrierPosition { get; private set; }
    public string? TransferOwnerId { get; private set; }
    public string? WorkpieceInstanceId { get; private set; }
    internal bool IsSlipping { get; private set; }
    public WaferHandlerOwnershipState? TransferOwnershipState { get; private set; }
    private bool IsOnAuthoredCarrier =>
        TransferOwnershipState is null
            or WaferHandlerOwnershipState.Source
            or WaferHandlerOwnershipState.Destination;

    public void Tick(ConveyorRuntimeState conveyor, Func<ConveyorMaterialTravel, IReadOnlyList<ConveyorMaterialSlip>>? selectSlip = null,
        Action<ConveyorMaterialSlipObservation>? observeSlip = null)
    {
        IsSlipping = false;
        if (!IsPresent || !IsOnAuthoredCarrier)
        {
            return;
        }

        if (!conveyor.IsRunning)
        {
            UpdateCarrierPosition(conveyor);
            return;
        }

        double radians = conveyor.RotationDegrees * Math.PI / 180d;
        double cosine = Math.Cos(radians);
        double sine = Math.Sin(radians);
        double deltaX = X - conveyor.X;
        double deltaY = Y - conveyor.Y;
        double localX = (deltaX * cosine) + (deltaY * sine);
        double localY = (-deltaX * sine) + (deltaY * cosine);
        double maximumTravel =
            (conveyor.Configuration.Size.Width - Configuration.Size.Width) / 2d;
        double travel = conveyor.TravelThisTick;
        localX = selectSlip is not null && WorkpieceInstanceId is { } productId && travel != 0
            ? ApplySlip(conveyor.Configuration.Id, productId, localX, maximumTravel, travel, selectSlip, observeSlip)
            : Math.Clamp(localX + travel, -maximumTravel, maximumTravel);
        X = conveyor.X + (localX * cosine) - (localY * sine);
        Y = conveyor.Y + (localX * sine) + (localY * cosine);
        CarrierPosition = localX;
    }

    private double ApplySlip(string conveyorId, string productId, double startX, double maximumTravel, double travel,
        Func<ConveyorMaterialTravel, IReadOnlyList<ConveyorMaterialSlip>> select, Action<ConveyorMaterialSlipObservation>? observe)
    {
        double before = _encoderTravel;
        double after = before + travel;
        var selected = select(new(conveyorId, productId, before, after));
        for (int index = 0; index < selected.Count; index++)
        {
            var zone = selected[index];
            _slipZones ??= [];
            if (!_slipZones.Contains(zone)) _slipZones.Add(zone);
        }
        double lost = LostTravel(before, after);
        double endX = PositionAfter(after, lost);
        IsSlipping = lost > 0;
        if (observe is not null && _slipZones is not null)
        {
            foreach (var zone in _slipZones)
            {
                if (zone.Overlap(before, after) <= 0) continue;
                double boundary = travel > 0 ? zone.EndMillimeters : zone.StartMillimeters;
                bool final = travel > 0 ? after >= boundary : after <= boundary;
                double observedEncoder = final ? boundary : after;
                double observedX = final ? PositionAfter(boundary, LostTravel(before, boundary)) : endX;
                observe(new(conveyorId, productId, observedEncoder, _materialTravel + observedX - startX, zone.Percent, final, zone.ConditionId));
            }
        }
        _encoderTravel = after;
        _materialTravel += endX - startX;
        return endX;

        double PositionAfter(double encoder, double lostTravel) =>
            Math.Clamp(startX + (encoder - before - Math.Sign(travel) * lostTravel), -maximumTravel, maximumTravel);
    }

    private double LostTravel(double from, double to)
    {
        double lost = 0;
        if (_slipZones is not null)
            foreach (var zone in _slipZones) lost += zone.LostTravel(from, to);
        return lost;
    }

    public void UpdateCarrierPosition(ConveyorRuntimeState conveyor)
    {
        double radians = conveyor.RotationDegrees * Math.PI / 180d;
        CarrierPosition = ((X - conveyor.X) * Math.Cos(radians))
            + ((Y - conveyor.Y) * Math.Sin(radians));
    }

    public void AttachTransferOwner(string ownerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (TransferOwnerId is not null)
        {
            throw new InvalidOperationException(
                $"Workpiece '{Configuration.Id}' already has transfer owner '{TransferOwnerId}'.");
        }

        TransferOwnerId = ownerId;
        TransferOwnershipState = WaferHandlerOwnershipState.Source;
    }

    public void ApplyTransferTransition(WaferHandlerOwnershipState ownershipState)
    {
        if (TransferOwnerId is null)
        {
            throw new InvalidOperationException(
                $"Workpiece '{Configuration.Id}' has no transfer owner.");
        }

        TransferOwnershipState = ownershipState;
    }

    public void AssignWorkpieceInstanceId(string workpieceInstanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workpieceInstanceId);
        if (!IsPresent)
        {
            throw new InvalidOperationException($"Workpiece '{Configuration.Id}' is not present.");
        }
        if (WorkpieceInstanceId is not null)
        {
            throw new InvalidOperationException(
                $"Workpiece '{Configuration.Id}' already has instance id '{WorkpieceInstanceId}'.");
        }

        WorkpieceInstanceId = workpieceInstanceId;
    }

    public bool TryFeed(string workpieceInstanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workpieceInstanceId);
        if (IsPresent || TransferOwnerId is not null || WorkpieceInstanceId is not null)
        {
            return false;
        }

        base.Reset();
        ResetTravel();
        IsPresent = true;
        TransferOwnershipState = null;
        WorkpieceInstanceId = workpieceInstanceId;
        return true;
    }

    public bool TryEject()
    {
        if (!IsPresent || TransferOwnerId is not null)
        {
            return false;
        }

        IsPresent = false;
        WorkpieceInstanceId = null;
        return true;
    }

    public override void Reset()
    {
        base.Reset();
        ResetTravel();
        IsPresent = WorkpieceConfiguration.InitiallyPresent;
        WorkpieceInstanceId = null;
        TransferOwnershipState = TransferOwnerId is null
            ? null
            : WaferHandlerOwnershipState.Source;
    }

    private void ResetTravel()
    {
        _encoderTravel = 0;
        _materialTravel = 0;
        _slipZones = null;
        IsSlipping = false;
    }

    public override LayoutComponentSnapshot CaptureSnapshot() =>
        new(
            Configuration.Id,
            Configuration.Name,
            Configuration.Kind,
            X,
            Y,
            RotationDegrees,
            Configuration.Size.Width,
            Configuration.Size.Height,
            null,
            null,
            CarrierComponentId: IsOnAuthoredCarrier
                ? WorkpieceConfiguration.ConveyorComponentId
                : null,
            CarrierPosition: IsOnAuthoredCarrier
                ? CarrierPosition
                : null,
            WorkpieceType: WorkpieceConfiguration.Type,
            InspectionState: WorkpieceConfiguration.InspectionState,
            TransferOwnerId: TransferOwnerId,
            TransferOwnershipState: TransferOwnershipState,
            WorkpieceInstanceId: WorkpieceInstanceId,
            IsWorkpiecePresent: IsPresent);
}
