using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Simulation.Workpieces;

/// <summary>Required blocking inspections committed by the actual sequence path of one product.</summary>
internal sealed class ProductImageInspectionPath(IReadOnlySet<string> managedCameras)
{
    private readonly List<Inspection> _inspections = [];
    private readonly HashSet<(string UnitId, string CameraId)> _failedCameras = [];
    private readonly HashSet<(string UnitId, string CameraId)> _reinspectionAllowed = [];
    private Inspection? _active;

    internal bool Manages(string cameraId) => managedCameras.Contains(cameraId);
    internal int RequiredCount => _inspections.Count;
    internal int CompletedCount => _inspections.Count - (_active is null ? 0 : 1);
    internal bool HasPending => _active is not null;
    internal bool HasNg => _failedCameras.Count > 0;

    internal bool Require(AutomaticImageInspectionRoute route)
    {
        if (_active is not null || !Manages(route.CameraId)) return false;
        _active = new Inspection(route, _reinspectionAllowed.Remove((route.UnitId, route.CameraId)));
        _inspections.Add(_active);
        return true;
    }

    // An explicit NG branch can request a retest in this unit. The earlier result
    // stays effective until that same camera returns a valid retest result.
    internal void AllowReinspection(string unitId, string? cameraId)
    {
        foreach (var failed in _failedCameras)
            if (failed.UnitId == unitId && (cameraId is null || failed.CameraId == cameraId))
                _reinspectionAllowed.Add(failed);
    }

    internal void EndUnitVisit(string unitId) => _reinspectionAllowed.RemoveWhere(camera => camera.UnitId == unitId);

    internal bool Bind(AutomaticImageInspectionAcquisition acquisition)
    {
        if (_active is not { Acquisition: null } current || current.Route != acquisition.Route
            || _inspections.Any(inspection => inspection.Acquisition?.AcquisitionId == acquisition.AcquisitionId)) return false;
        current.Acquisition = acquisition;
        return true;
    }

    internal bool IsAwaiting(AutomaticImageInspectionAcquisition acquisition) => _active?.Acquisition == acquisition;

    internal bool Consume(string? sequenceId, string? stepId, string cameraId, string acquisitionId,
        string? productId, SequenceVisionResultState state, VirtualCameraExternalResultEvidence? evidence)
    {
        if (_active is not { Acquisition: { } acquired } current
            || acquired.Route.SequenceId != sequenceId || acquired.Route.WaitStepId != stepId || acquired.Route.CameraId != cameraId
            || acquired.AcquisitionId != acquisitionId || acquired.ProductId != productId
            || evidence is not { Status: ExternalInspectionResultStatus.Completed }
            || evidence.Correlation.SequenceId != sequenceId || evidence.Correlation.StepId != acquired.Route.TriggerStepId
            || evidence.Correlation.CameraId != cameraId || evidence.Correlation.FrameId != acquisitionId
            || evidence.Correlation.AcquisitionId != acquisitionId || evidence.Correlation.InputSha256 != acquired.InputSha256
            || evidence.Outcome != (state == SequenceVisionResultState.Passed ? ExternalInspectionOutcome.Pass : ExternalInspectionOutcome.Ng)) return false;

        current.Result = evidence.Outcome;
        var camera = (acquired.Route.UnitId, acquired.Route.CameraId);
        if (current.Result == ExternalInspectionOutcome.Ng) _failedCameras.Add(camera);
        else if (current.IsReinspection) _failedCameras.Remove(camera);
        _active = null;
        return true;
    }

    private sealed class Inspection(AutomaticImageInspectionRoute route, bool isReinspection)
    {
        internal AutomaticImageInspectionRoute Route { get; } = route;
        internal bool IsReinspection { get; } = isReinspection;
        internal AutomaticImageInspectionAcquisition? Acquisition { get; set; }
        internal ExternalInspectionOutcome? Result { get; set; }
    }
}
