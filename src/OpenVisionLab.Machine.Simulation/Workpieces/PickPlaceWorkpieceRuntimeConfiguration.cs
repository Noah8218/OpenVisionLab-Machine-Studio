namespace OpenVisionLab.Machine.Simulation.Workpieces;

public enum PickPlaceWorkpieceState
{
    Available,
    Attached,
    Placed
}

public sealed record PickPlaceWorkpieceRuntimeConfiguration(
    string Id,
    string Name,
    string XAxisId,
    string YAxisId,
    string GripperSignalId,
    double PickX,
    double PickY);

public sealed record PickPlaceWorkpieceSnapshot(
    string Id,
    string Name,
    PickPlaceWorkpieceState State,
    double X,
    double Y);

public sealed record PickPlaceWorkpieceTransition(
    PickPlaceWorkpieceState PreviousState,
    PickPlaceWorkpieceState CurrentState,
    double X,
    double Y);

internal interface IPickPlaceRuntime
{
    string XAxisId { get; }
    string YAxisId { get; }
    string GripperSignalId { get; }
    PickPlaceWorkpieceTransition? Tick(double axisX, double axisY, bool gripperClosed);
    void Reset();
    PickPlaceWorkpieceSnapshot CaptureSnapshot();
}
