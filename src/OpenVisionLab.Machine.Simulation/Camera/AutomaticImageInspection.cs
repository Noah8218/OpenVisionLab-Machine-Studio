namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>One explicitly armed 2D blocking capture in a unit sequence.</summary>
public sealed record AutomaticImageInspectionRoute(string UnitId, string SequenceId, string TriggerStepId,
    string WaitStepId, string CameraId, string CameraRecipe);

/// <summary>The product, location and frame identity recorded by the engine at its inspection boundary.</summary>
public sealed record AutomaticImageInspectionAcquisition(AutomaticImageInspectionRoute Route, string ProductId,
    string AcquisitionId, string InputSha256, int TimeoutMs);
