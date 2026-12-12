using System.Security.Cryptography;
using System.Text;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using Decision = OpenVisionLab.Machine.Modules.Conditions.Runtime.SimulationExecutionConditionRuntime.Decision;

using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Modules.Conditions.Runtime;

internal sealed class CameraExecutionConditionsRuntime : ICameraExecutionConditionPort
{
    private static readonly ExternalInspectionConsumerIdentity Consumer = new("machine-studio.local-inspection", "1", "local", "Simulation");
    private static readonly SimulationExecutionConditionKind[] ResponseKinds = [
        SimulationExecutionConditionKind.ExternalInspectionResponseOmission, SimulationExecutionConditionKind.ExternalInspectionResponseDelay,
        SimulationExecutionConditionKind.ExternalInspectionResponseRejection, SimulationExecutionConditionKind.ExternalInspectionResponseDuplicate];
    private readonly SimulationExecutionConditionRuntime _rules;
    private readonly SimulationRuntimeConfiguration _configuration;
    private readonly HashSet<string> _triggerTargets;
    private readonly Dictionary<(string CameraId, StepLocation Location), TriggerAttempt> _triggers = [];
    private readonly Dictionary<string, Acquisition> _acquisitions = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Response> _responses = [];
    private readonly PriorityQueue<(Response Response, bool Duplicate), (TimeSpan Time, long Order)> _scheduled = new();
    private long _scheduledOrder;
    private TimeSpan _time;

    internal CameraExecutionConditionsRuntime(SimulationExecutionConditionRuntime rules, SimulationExecutionConditions options,
        SimulationRuntimeConfiguration configuration)
    {
        _rules = rules;
        _configuration = configuration;
        _triggerTargets = options.Conditions.Where(item => item.Kind is SimulationExecutionConditionKind.CameraTriggerOmission or SimulationExecutionConditionKind.CameraTriggerDelay)
            .Select(item => item.TargetId).ToHashSet(StringComparer.Ordinal);
        UsesLocalExternalResponder = CameraExecutionConditionTargets.CanUseLocalExternalResponder(configuration, options);
    }

    public bool UsesLocalExternalResponder { get; }

    public bool UsesLocalCamera(DeterministicVirtualCamera camera) => UsesLocalExternalResponder && LocalInspectionRoute.UsesExternalVerdict(camera.Configuration);


    public CameraTriggerGate BeforeTrigger(DeterministicVirtualCamera camera, StepLocation location, TimeSpan entry,
        TimeSpan now, string? productId, string basis)
    {
        if (_acquisitions.TryGetValue(camera.Id, out var previous) && now > previous.Deadline && camera.State == VirtualCameraState.AwaitingExternalResult)
            camera.DiscardConditionCapture(previous.AcquisitionId);

        if (!_triggerTargets.Contains(camera.Id)) return default;
        if (camera.State is not (VirtualCameraState.Idle or VirtualCameraState.FrameReady)) return default;

        var key = (camera.Id, location);
        if (!_triggers.TryGetValue(key, out var attempt) || attempt.Entry != entry)
        {
            var decisions = _rules.AdvanceDecisions(SimulationExecutionConditionKind.CameraTriggerOmission, camera.Id, location)
                .Concat(_rules.AdvanceDecisions(SimulationExecutionConditionKind.CameraTriggerDelay, camera.Id, location)).ToArray();
            if (decisions.Length == 0) return default;
            bool omitted = decisions.Any(item => item.Applied && item.Spec.Kind == SimulationExecutionConditionKind.CameraTriggerOmission);
            int delay = Delay(decisions);
            attempt = new(Guid.NewGuid(), entry, now + TimeSpan.FromMilliseconds(delay), productId, decisions);
            string raw = $"trigger={attempt.Id:N};accepted=true;{basis}";
            foreach (var decision in decisions)
                _rules.Record(decision, raw, $"delivery={(omitted ? "omitted" : delay > 0 ? "queued" : "ready")};delayMs={delay}",
                    decision.Applied, "CameraTriggerAccepted", productId);
            if (omitted)
            {
                camera.DiscardConditionCapture(camera.CaptureSnapshot().CurrentAcquisitionId);
                return new(new SequenceCameraTriggerResult(false, null,
                    new SequenceContextError(SequenceContextErrorCode.Rejected, "The camera trigger was omitted before acquisition.")
                    { CameraTriggerOmitted = true, CameraTriggerCameraId = camera.Id, CameraTriggerProductId = productId }), attempt.Id);
            }
            _triggers[key] = attempt;
        }

        if (attempt.ProductId != productId)
        {
            _triggers.Remove(key);
            return new(SequenceCameraTriggerResult.Failure(SequenceContextErrorCode.Rejected, "The product changed before the camera trigger reached the camera."), attempt.Id);
        }
        return now < attempt.Due ? new(SequenceCameraTriggerResult.Waiting(), attempt.Id) : new(null, attempt.Id);
    }

    public void CameraTriggered(DeterministicVirtualCamera camera, StepLocation location, TimeSpan now,
        Guid? triggerId, string acquisitionId, string? productId, string basis)
    {
        if (_triggers.Remove((camera.Id, location), out var attempt) && triggerId == attempt.Id)
            foreach (var decision in attempt.Decisions)
                _rules.Record(decision, $"trigger={attempt.Id:N};{basis}", $"delivery=started;acquisition={acquisitionId};{basis}",
                    decision.Applied, "CameraTriggerDelivered", productId);

        if (!UsesLocalCamera(camera) || location.SequenceId is not { } sequenceId || location.StepId is not { } stepId) return;
        var sequence = _configuration.Sequences.First(item => item.Id == sequenceId);
        if (!sequence.TryGetStep(stepId, out var step) || step is not TriggerCameraStep trigger
            || LocalInspectionRoute.LocalWait(sequence, trigger) is not { } wait) return;
        _acquisitions[camera.Id] = new(triggerId ?? Guid.NewGuid(), location, acquisitionId, productId, now + wait.Timeout);
    }

    public void Advance(long tick, TimeSpan time, IReadOnlyList<DeterministicVirtualCamera> cameras, SimulationRuntimeIdentity identity,
        Func<ApplyExternalInspectionResultCommand, SimulationCommandResult> receive)
    {
        if (!UsesLocalExternalResponder) return;
        _time = time;
        foreach (var camera in cameras)
        {
            if (camera.State != VirtualCameraState.AwaitingExternalResult || !_acquisitions.TryGetValue(camera.Id, out var acquisition)
                || acquisition.RequestCreated) continue;
            var captured = camera.CaptureSnapshot();
            if (captured.CurrentAcquisitionId != acquisition.AcquisitionId || captured.WorkpieceId != acquisition.ProductId || captured.FrameEvidence is not { } frame) continue;
            acquisition.RequestCreated = true;
            QueueResponse(time, identity, camera, acquisition, frame);
        }

        while (_scheduled.TryPeek(out var entry, out var due) && due.Time <= time)
        {
            _scheduled.Dequeue();
            var response = entry.Response;
            var outcome = receive(response.Command);
            string disposition = !outcome.IsAccepted ? "ignored" : entry.Duplicate ? "duplicate"
                : response.Command.Status == ExternalInspectionResultStatus.Failed ? "rejected" : "used";
            string reason = outcome.IsAccepted ? disposition : outcome.Detail is "UnknownLocalRequest" or "SequenceWaitExpired" or "AcquisitionReplaced" or "RunClosed"
                ? outcome.Detail : outcome.ErrorCode.ToString();
            var raw = $"{response.Identity};result={response.Command.MessageChain.ResultMessageId:N}";
            foreach (var decision in response.Decisions)
                _rules.Record(decision, raw, $"response={disposition};reason={reason}",
                    decision.Applied, outcome.IsAccepted && !entry.Duplicate ? "ExternalResponseUsed" : "ExternalResponseIgnored",
                    response.Acquisition.ProductId, (tick, time));
            if (entry.Duplicate || !response.Duplicate) _responses.Remove(response.Command.MessageChain.ResultMessageId);
        }
    }

    public string? RejectionReason(ApplyExternalInspectionResultCommand command, DeterministicVirtualCamera camera)
    {
        if (!_responses.TryGetValue(command.MessageChain.ResultMessageId, out var response) || !ReferenceEquals(response.Command, command)) return "UnknownLocalRequest";
        if (_time > response.Acquisition.Deadline) return "SequenceWaitExpired";
        if (!_acquisitions.TryGetValue(camera.Id, out var current) || !ReferenceEquals(response.Acquisition, current)
            || camera.CurrentWorkpieceInstanceId != current.ProductId) return "AcquisitionReplaced";
        return null;
    }

    public void Clear()
    {
        foreach (var trigger in _triggers.Values)
            foreach (var decision in trigger.Decisions)
                _rules.Record(decision, $"trigger={trigger.Id:N}", "delivery=cancelled;reason=runClosed", decision.Applied,
                    "CameraTriggerIgnored", trigger.ProductId);
        foreach (var entry in _scheduled.UnorderedItems.Select(item => item.Element.Response).Distinct())
            foreach (var decision in entry.Decisions)
                _rules.Record(decision, entry.Identity, "response=ignored;reason=runClosed", decision.Applied,
                    "ExternalResponseIgnored", entry.Acquisition.ProductId);
        _triggers.Clear();
        _acquisitions.Clear();
        _responses.Clear();
        _scheduled.Clear();
    }

    private void QueueResponse(TimeSpan time, SimulationRuntimeIdentity runtime, DeterministicVirtualCamera camera, Acquisition acquisition, VirtualCameraFrameEvidence frame)
    {
        var decisions = ResponseKinds.SelectMany(kind => _rules.AdvanceDecisions(kind, camera.Id, acquisition.Location)).ToArray();
        bool omitted = decisions.Any(item => item.Applied && item.Spec.Kind == SimulationExecutionConditionKind.ExternalInspectionResponseOmission);
        bool rejected = decisions.Any(item => item.Applied && item.Spec.Kind == SimulationExecutionConditionKind.ExternalInspectionResponseRejection);
        bool duplicate = decisions.Any(item => item.Applied && item.Spec.Kind == SimulationExecutionConditionKind.ExternalInspectionResponseDuplicate);
        var request = Guid.NewGuid();
        var transaction = Guid.NewGuid();
        var acknowledgement = Guid.NewGuid();
        var result = Guid.NewGuid();
        int delay = Delay(decisions);
        string identity = $"trigger={acquisition.TriggerId:N};request={request:N};acquisition={acquisition.AcquisitionId};frame={frame.FrameId}";
        foreach (var decision in decisions)
            _rules.Record(decision, identity, $"response={(omitted ? "omitted" : rejected ? "rejected" : "scheduled")};delayMs={delay};duplicate={duplicate.ToString().ToLowerInvariant()}",
                decision.Applied, "ExternalRequest", acquisition.ProductId);
        if (omitted) return;

        var provider = camera.InspectionProvider;
        var route = acquisition.Location;
        var correlation = new ExternalInspectionCorrelationIdentity(runtime.ProjectId!, _configuration.ExecutionConditionProject!.Schema,
            route.SequenceId!, route.StepId!, camera.Id, acquisition.AcquisitionId, frame.FrameId, "mm",
            provider == CameraInspectionProvider.External3D ? "ThreeD" : "TwoD", provider == CameraInspectionProvider.External3D ? "HeightMap" : "Image",
            frame.ContentSha256, Digest($"{route.SequenceId}|{route.StepId}|{camera.CaptureSnapshot().CurrentRecipeId}"), Consumer);
        var status = rejected ? ExternalInspectionResultStatus.Failed : ExternalInspectionResultStatus.Completed;
        var verdict = rejected ? ExternalInspectionOutcome.ExecutionError : camera.Configuration.PlaceholderDecision == PlaceholderInspectionDecision.Pass
            ? ExternalInspectionOutcome.Pass : ExternalInspectionOutcome.Ng;
        var chain = new ExternalInspectionMessageChain(transaction, request, transaction, request, acknowledgement,
            transaction, request, acknowledgement, result, Digest($"{identity};result={result:N};status={status};verdict={verdict}"));
        var command = new ApplyExternalInspectionResultCommand(runtime, chain, correlation, correlation, Consumer, Consumer, true, status, verdict, null);
        var response = new Response(command, acquisition, identity, decisions, duplicate);
        _responses.Add(result, response);
        var due = time + TimeSpan.FromMilliseconds(delay);
        _scheduled.Enqueue((response, false), (due, ++_scheduledOrder));
        if (duplicate) _scheduled.Enqueue((response, true), (due, ++_scheduledOrder));
    }

    private int Delay(Decision[] decisions) => decisions.Where(item => item.Applied && item.Spec.Kind is
        SimulationExecutionConditionKind.CameraTriggerDelay or SimulationExecutionConditionKind.ExternalInspectionResponseDelay)
        .Select(_rules.SampleDelay).DefaultIfEmpty(0).Max();

    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed record TriggerAttempt(Guid Id, TimeSpan Entry, TimeSpan Due, string? ProductId, Decision[] Decisions);

    private sealed record Acquisition(Guid TriggerId, StepLocation Location, string AcquisitionId, string? ProductId, TimeSpan Deadline)
    {
        internal bool RequestCreated { get; set; }
    }

    private sealed record Response(ApplyExternalInspectionResultCommand Command, Acquisition Acquisition, string Identity, Decision[] Decisions, bool Duplicate);
}
