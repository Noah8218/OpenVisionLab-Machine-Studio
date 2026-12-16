using System.Text.Json;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Simulation.History;

public sealed record SimulationRunTerminal(string RunId, long RuntimeGeneration,
    IReadOnlyList<SequenceExecutionSnapshot> Sequences, IReadOnlyDictionary<string, object> Extensions);

public sealed record ObservedSequenceConnection(string RunId, long RuntimeGeneration, SequenceSignalConnection Connection,
    long? WaitObservedTick, long? CommandObservedTick);

public interface ISimulationRunRecordSource
{
    ChannelReader<MachineRunRecord> RunRecordReader { get; }
    string? ActiveRunId { get; }
    ActiveRunCaptureSnapshot? ActiveCaptures => null;
    SimulationRunTerminal? LastTerminalRun => null;
}

/// <summary>Collects on the simulation worker before UI snapshot throttling; never performs file or UI work.</summary>
internal sealed class SimulationRunRecorder
{
    private readonly Channel<MachineRunRecord> _completed = Channel.CreateUnbounded<MachineRunRecord>(new() { SingleWriter = true, SingleReader = true });
    private ConditionalWeakTable<RunCylinderStopRecord, Task<CylinderStopSignals?>>? _cylinderResetObservations;
    private (string RunId, TaskCompletionSource<CylinderStopSignals?> Result)? _pendingCylinderReset;
    private LiveCaptureMailbox? _liveCaptureMailbox;
    private readonly Dictionary<string, RunProductRecord> _products = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunCaptureRecord> _captures = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Camera, string Acquisition), RunCaptureSequenceLocation> _acceptedSequenceCaptures = [];
    private readonly Dictionary<(string Camera, string? Unit, string Sequence, string Step, long Cycle), int> _captureOccurrences = [];
    private long _acceptedCaptureOrder;
    private readonly Dictionary<string, RunCaptureSnapshot> _captureSnapshots = new(StringComparer.Ordinal);
    private readonly HashSet<string> _lastAcquisitions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sequenceIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _previousExits = new(StringComparer.Ordinal);
    private readonly HashSet<string> _previousMaterialProducts = new(StringComparer.Ordinal);
    private IRunDetailRecorder? _details;
    private SimulationRuntimeConfiguration? _configuration;
    private List<object>? _executionOptionEvents;
    private ExecutionOptionRecording? _executionOptionRecording;
    private int _fixedBaseOk, _fixedBaseNg;
    private long _startingFeedCount;
    private RunRecordingContext? _context;
    private MachineRunRecord? _active;
    internal IRunTimingRecorder? Timing => _details?.Timing;
    private SimulationSnapshot? _last;
    private RunCylinderStopRecord? _cylinderStop;
    private bool _manual;
    private long _captureRevision;
    private long _activeGeneration;
    private ActiveRunCaptureSnapshot? _activeCaptures;
    private SimulationRunTerminal? _lastTerminalRun;
    private IReadOnlyList<SequenceSignalConnection> _sequenceSignalConnections = [];
    private IReadOnlyDictionary<string, string?> _sequenceUnitIds = new Dictionary<string, string?>();
    internal ImmutableArray<ObservedSequenceConnection> ObservedSequenceConnections { get; private set; } = [];

    internal ChannelReader<MachineRunRecord> Reader => _completed.Reader;
    internal string? ActiveRunId => Volatile.Read(ref _active)?.Id;
    internal ActiveRunCaptureSnapshot? ActiveCaptures => Volatile.Read(ref _activeCaptures);
    internal SimulationRunTerminal? LastTerminalRun => Volatile.Read(ref _lastTerminalRun);

    internal void RecordExecutionOptionEvent(object extension)
    {
        if (_context is not null) (_executionOptionEvents ??= []).Add(extension);
    }

    internal void ArmExecutionOptions(ExecutionOptionRecording recording) => _executionOptionRecording = recording;

    internal void DiscardUnstartedExecutionConditions()
    {
        if (_active is null)
        {
            _executionOptionEvents = null;
            _executionOptionRecording = null;
        }
    }

    internal bool TrySetLiveCaptureMailbox(LiveCaptureMailbox? mailbox)
    {
        if (mailbox is not null && !mailbox.TryBind(this)) return false;
        var prior = Interlocked.Exchange(ref _liveCaptureMailbox, mailbox);
        if (!ReferenceEquals(prior, mailbox)) prior?.Close();
        return true;
    }

    internal void Configure(RunRecordingContext? context, IReadOnlyList<SequenceSignalConnection>? sequenceSignalConnections = null,
        IReadOnlyDictionary<string, string?>? sequenceUnitIds = null, SimulationRuntimeConfiguration? configuration = null)
    {
        Volatile.Read(ref _liveCaptureMailbox)?.Invalidate("Configure");
        Finish("Stopped");
        EndCylinderResetObservation();
        Volatile.Write(ref _lastTerminalRun, null);
        _context = context;
        _sequenceSignalConnections = sequenceSignalConnections ?? [];
        _sequenceUnitIds = sequenceUnitIds ?? new Dictionary<string, string?>();
        _configuration = configuration;
        ObservedSequenceConnections = [];
        _lastAcquisitions.Clear();
        ClearSequenceCaptureLocations();
        _last = null;
    }

    internal void Observe(SimulationSnapshot snapshot)
    {
        var sequenceRunning = snapshot.Sequences.Any(sequence => sequence.Status == SequenceExecutionStatus.Running) || snapshot.AutomaticRun.IsActive;
        var manualRunning = snapshot.ControlOwner == SimulationControlOwner.Manual && snapshot.RunMode == SimulationRunMode.RealTime;
        var running = sequenceRunning || manualRunning;
        if (_active is null && running && _context is not null)
        {
            EndCylinderResetObservation();
            Volatile.Write(ref _lastTerminalRun, null);
            _products.Clear();
            _captures.Clear();
            _captureSnapshots.Clear();
            _captureRevision = 0;
            _activeGeneration = snapshot.RuntimeGeneration;
            _startingFeedCount = _last?.RuntimeGeneration == _activeGeneration ? _last.MaterialSupply?.SuccessfulFeedCount ?? 0 : 0;
            _sequenceIds.Clear();
            _previousExits.Clear();
            _previousMaterialProducts.Clear();
            _cylinderStop = null;
            ObservedSequenceConnections = [];
            _fixedBaseOk = _last?.MaterialSupply?.FixedOkCycles ?? 0;
            _fixedBaseNg = _last?.MaterialSupply?.FixedNgCycles ?? 0;
            if (_last is { } before && before.RuntimeGeneration == _activeGeneration)
            {
                foreach (var exit in before.UnitMaterialExits) _previousExits.Add(exit.InstanceId);
                foreach (var slot in before.UnitMaterialSlots)
                {
                    if (slot.InstanceId is { } id) _previousMaterialProducts.Add(id);
                    _previousMaterialProducts.UnionWith(slot.QueuedInstanceIds);
                }
                foreach (var position in before.MaterialPositions)
                    _previousMaterialProducts.UnionWith(position.Occupants.OfType<string>());
                _previousMaterialProducts.UnionWith(_previousExits);
            }
            _manual = manualRunning && !sequenceRunning;
            _details = RunHistoryProviders.Current?.Begin(_context, _configuration, _sequenceUnitIds, snapshot, _last, sequenceRunning);
            _active = new()
            {
                Id = Guid.NewGuid().ToString("N"), RecipeId = _context.RecipeId, RecipeName = _context.RecipeName,
                AppliedRecipeJson = _context.AppliedRecipeJson, BuildIdentity = _context.BuildIdentity, ProjectPath = _context.ProjectPath, FirstUseAttempt = _context.FirstUseAttempt,
                StartedAtUtc = DateTimeOffset.UtcNow, StartedSimulationSeconds = snapshot.SimulationTime.TotalSeconds,
                Scope = string.Join(", ", snapshot.Sequences.Where(sequence => sequence.Status == SequenceExecutionStatus.Running).Select(sequence => sequence.SequenceId)),
                RuntimeSettingsJson = JsonSerializer.Serialize(ExecutionConditionProviders.Factory?.CaptureRunSettings(snapshot) ?? new { snapshot.TimeScale }),
                TargetFeedCount = snapshot.MaterialSupply?.TargetCount
            };
        }
        if (_active is not null)
        {
            foreach (var sequence in snapshot.Sequences.Where(sequence => sequence.Status == SequenceExecutionStatus.Running)) _sequenceIds.Add(sequence.SequenceId);
            foreach (var slot in snapshot.UnitMaterialSlots.Where(slot => slot.InstanceId is not null))
            {
                var previous = _products.GetValueOrDefault(slot.InstanceId!);
                _products[slot.InstanceId!] = new(slot.InstanceId!, slot.WorkpieceName, slot.UnitId, slot.State, slot.Verdict, null,
                    previous?.FirstObservedTick ?? snapshot.TickIndex, snapshot.TickIndex, NgSample: slot.NgSample, ExitPositionId: previous?.ExitPositionId,
                    ExitedSimulationSeconds: previous?.ExitedSimulationSeconds);
            }
            // 배출 목록은 실행 내내 누적되므로 이 반복은 스냅숏마다 같은 제품을 다시 쓴다. 배출 시각은 처음 관측한 스냅숏의 시각만 남긴다(평균 택트의 원천).
            foreach (var exit in snapshot.UnitMaterialExits.Where(exit => !_previousExits.Contains(exit.InstanceId)))
            {
                var previous = _products.GetValueOrDefault(exit.InstanceId);
                _products[exit.InstanceId] = new(exit.InstanceId, previous?.Name ?? string.Empty, exit.UnitId, "Exited", exit.Verdict, exit.Route,
                    previous?.FirstObservedTick ?? snapshot.TickIndex, snapshot.TickIndex, ExitPositionId: exit.ExitId, PusherId: exit.PusherId, NgSample: exit.NgSample || previous?.NgSample == true,
                    ExitedSimulationSeconds: previous?.ExitedSimulationSeconds ?? snapshot.SimulationTime.TotalSeconds,
                    SourcePositionId: exit.SourcePositionId, SourceRow: exit.SourceRow, SourceColumn: exit.SourceColumn,
                    SourceSlot: exit.SourceSlot, DestinationRow: exit.DestinationRow, DestinationColumn: exit.DestinationColumn);
            }
            foreach (var piece in snapshot.Workpieces)
                _products[piece.Id] = new(piece.Id, piece.Name, null, piece.State.ToString(), null, null,
                    _products.GetValueOrDefault(piece.Id)?.FirstObservedTick ?? snapshot.TickIndex, snapshot.TickIndex, "Component");
            foreach (var sequence in snapshot.Sequences) RecordSequenceConnection(snapshot.TickIndex, sequence);
            _details?.Observe(snapshot, _sequenceIds);
            foreach (var camera in snapshot.Cameras)
                RecordCapture(camera, snapshot.TickIndex, snapshot);
            if (snapshot.TickIndex >= (_last?.TickIndex ?? 0)) _last = snapshot;
            if (!running && !_manual)
            {
                var participating = snapshot.Sequences.Where(sequence => _sequenceIds.Contains(sequence.SequenceId)).ToArray();
                var faulted = participating.Any(sequence => sequence.Status == SequenceExecutionStatus.Faulted);
                Finish(faulted ? "Faulted" : participating.Length > 0 && participating.All(sequence => sequence.Status == SequenceExecutionStatus.Completed) ? "Completed" : "Stopped");
            }
        }
        else _last = snapshot;
        // Only the preceding visible camera results can carry over into a new record.
        _lastAcquisitions.Clear();
        foreach (var camera in snapshot.Cameras)
            if (camera.Result?.AcquisitionId is { } id) _lastAcquisitions.Add(id);
        if (_active is { } active && (_activeCaptures is not { } published || published.Revision != _captureRevision || published.RunId != active.Id))
            Volatile.Write(ref _activeCaptures, new(active.RecipeId, _activeGeneration, active.Id, _captureRevision, _captureSnapshots.Values.ToImmutableArray()));
    }

    internal void RecordCylinderStop(RunCylinderStopRecord? stop) => _cylinderStop = stop;

    internal Func<RunCylinderStopRecord, Task<CylinderStopSignals?>?> ObserveCylinderResets()
    {
        var observations = LazyInitializer.EnsureInitialized(ref _cylinderResetObservations);
        return stop => observations.TryGetValue(stop, out var result) ? result : null;
    }

    internal void RecordCylinderReset(string runId, CylinderStopSignals signals)
    {
        if (_pendingCylinderReset?.RunId == runId) EndCylinderResetObservation(signals);
    }

    private void EndCylinderResetObservation(CylinderStopSignals? signals = null)
    {
        var pending = _pendingCylinderReset;
        _pendingCylinderReset = null;
        pending?.Result.TrySetResult(signals);
    }

    internal void RecordAlarmScene(string code, string message, long tick, TimeSpan time, SimulationSnapshot snapshot) =>
        _details?.RecordAlarmScene(code, message, tick, time, snapshot);

    internal void RecordAnalogComparison(RunAnalogComparison comparison) => _details?.RecordAnalogComparison(comparison);

    internal void RecordConditionStep(SequenceExecutionSnapshot before, SequenceExecutionResult result, string? productBefore,
        string? productAfter, TimeSpan time, TimeSpan fixedStep, bool stoppedOnFault, IReadOnlyList<ServoAxisComponent> axes) =>
        _details?.RecordConditionStep(before, result, productBefore, productAfter, time, fixedStep, stoppedOnFault, axes,
            _executionOptionRecording?.ExpectedSequenceId, _executionOptionRecording?.ExpectedStepId);

    internal void RecordCaptureScene(string code, VirtualCameraSnapshot camera, long tick, TimeSpan time, SimulationSnapshot snapshot) =>
        _details?.RecordCaptureScene(code, camera, tick, time, snapshot);

    internal void Complete(bool faulted)
    {
        Interlocked.Exchange(ref _liveCaptureMailbox, null)?.Close();
        Finish(faulted ? "Faulted" : "Stopped");
        EndCylinderResetObservation();
        _completed.Writer.TryComplete();
    }

    internal void Stop()
    {
        Volatile.Read(ref _liveCaptureMailbox)?.Invalidate("Reset");
        Finish("Stopped");
        Volatile.Write(ref _lastTerminalRun, null);
        ObservedSequenceConnections = [];
        _lastAcquisitions.Clear();
        _last = null;
    }

    private void RecordSequenceConnection(long tick, SequenceExecutionSnapshot sequence)
    {
        if (_sequenceSignalConnections.Count == 0 || _active is null || _manual ||
            sequence.Status != SequenceExecutionStatus.Running || sequence.CurrentStepId is not { } stepId ||
            (sequence.ActiveSequenceId ?? sequence.SequenceId) != sequence.SequenceId) return;

        foreach (var link in _sequenceSignalConnections)
        {
            if (link.SequenceId != sequence.SequenceId || link.UnitId != sequence.UnitId) continue;
            bool isWait = stepId == link.WaitStepId;
            if (!isWait && stepId != link.CommandStepId) continue;

            ObservedSequenceConnection? known = null;
            foreach (var observation in ObservedSequenceConnections)
            {
                if (observation.Connection != link) continue;
                known = observation;
                break;
            }
            if (known is null)
                ObservedSequenceConnections = ObservedSequenceConnections.Add(new(_active.Id, _activeGeneration,
                    link, isWait ? tick : null, isWait ? null : tick));
            else if (isWait && known.WaitObservedTick is null)
                ObservedSequenceConnections = ObservedSequenceConnections.Replace(known, known with { WaitObservedTick = tick });
            else if (!isWait && known.CommandObservedTick is null)
                ObservedSequenceConnections = ObservedSequenceConnections.Replace(known, known with { CommandObservedTick = tick });
        }
    }

    // 엔진 문에 걸린 경로는 스냅숏이 없으므로 직전 관측 스냅숏(_last)의 로봇 상태를 쓴다.
    internal void RecordCapture(VirtualCameraSnapshot camera, long tick) => RecordCapture(camera, tick, _last);

    internal void RecordAcceptedSequenceCapture(string camera, string acquisition, string? unit, string sequence, string step, long cycle)
    {
        if (_context is null || _acceptedSequenceCaptures.ContainsKey((camera, acquisition))) return;
        var key = (camera, unit, sequence, step, cycle);
        var occurrence = _captureOccurrences.GetValueOrDefault(key) + 1;
        _captureOccurrences[key] = occurrence;
        _acceptedSequenceCaptures.Add((camera, acquisition), new(unit, sequence, step, cycle, occurrence, ++_acceptedCaptureOrder));
    }

    private void ClearSequenceCaptureLocations()
    {
        _acceptedSequenceCaptures.Clear();
        _captureOccurrences.Clear();
        _acceptedCaptureOrder = 0;
    }

    internal void RecordCapture(VirtualCameraSnapshot camera, long tick, SimulationSnapshot? snapshot)
    {
        if (_active is null) return;
        var input = camera.Result?.NumericalInput ?? camera.NumericalInput;
        var height = input?.HeightMapMeasurement;
        bool notMeasurable = camera.State == VirtualCameraState.Faulted && camera.MeasurementFault;
        var failedExternalHeight = input?.IsRegisteredExternalHeight == true && camera.State == VirtualCameraState.Faulted
            ? camera.ExternalResultEvidence : null;
        bool pendingPixels = camera.PixelInspection is not null && camera.FrameEvidence is not null
            && camera.State is VirtualCameraState.Exposing or VirtualCameraState.Transferring;
        if (!pendingPixels && !notMeasurable && failedExternalHeight is null && camera.State is not (VirtualCameraState.FrameReady or VirtualCameraState.AwaitingExternalResult)) return;
        var acquisitionId = camera.Result?.AcquisitionId ?? camera.CurrentAcquisitionId;
        if (acquisitionId is null || _lastAcquisitions.Contains(acquisitionId) && !_captures.ContainsKey(acquisitionId)) return;
        var frame = camera.Result?.FrameEvidence ?? camera.FrameEvidence ?? input?.Frame;
        if (frame is null && camera.Result is null) return;
        var rawRaster = frame?.RawRaster;
        bool captureOnlyRaster = rawRaster is not null && height is null;
        var previous = _captures.GetValueOrDefault(acquisitionId);
        var hasExactPitch = frame is { PixelFormat: "Gray8" or "Mono8" } && frame.FrameId == acquisitionId
            && input is not null && input.Frame.FrameId == frame.FrameId && input.Frame.ContentSha256 == frame.ContentSha256
            && double.IsFinite(input.MillimetersPerPixelX) && input.MillimetersPerPixelX > 0
            && double.IsFinite(input.MillimetersPerPixelY) && input.MillimetersPerPixelY > 0;
        var productId = camera.Result?.WorkpieceInstanceId ?? camera.Result?.WorkpieceComponentId
            ?? (pendingPixels || notMeasurable || camera.State == VirtualCameraState.AwaitingExternalResult ? camera.WorkpieceId : null)
            ?? previous?.ProductId;
        // 기록 전용: 촬영 순간의 값이라 제품이 처음 정해진 기록에서만 정하고, 이후 로봇이 집어도 바꾸지 않는다.
        var heldByRobotId = productId is null ? null : snapshot?.Robots.FirstOrDefault(robot => robot.HeldInstanceId == productId)?.DeviceId;
        var captured = new RunCaptureRecord
        {
            AcquisitionId = acquisitionId, CameraId = camera.Id, ProductId = productId, HeldByRobotId = previous?.ProductId is null ? heldByRobotId : previous.HeldByRobotId,
            FrameId = frame?.FrameId, SourceRelativePath = frame?.SourceRelativePath, ContentSha256 = frame?.ContentSha256,
            Width = frame?.Width, Height = frame?.Height, PixelFormat = frame?.PixelFormat,
            MillimetersPerPixelX = previous?.MillimetersPerPixelX ?? (hasExactPitch ? input!.MillimetersPerPixelX : null),
            MillimetersPerPixelY = previous?.MillimetersPerPixelY ?? (hasExactPitch ? input!.MillimetersPerPixelY : null),
            Pixels = previous?.Pixels ?? input?.CopyInspectionBytes(), PreviewGray8 = previous?.PreviewGray8 ?? input?.CopyPreview(), RawRaster = rawRaster,
            ProductSample = frame?.ProductSample,
            IndustrialSampleKey = previous?.IndustrialSampleKey ?? frame?.IndustrialSampleKey,
            Verdict = captureOnlyRaster || camera.Result is null ? null : camera.Result.Decision == OpenVisionLab.Machine.Core.Devices.PlaceholderInspectionDecision.Pass ? "OK" : "NG",
            ResultJson = captureOnlyRaster ? null : input?.HeightReference is { } reference
                ? JsonSerializer.Serialize(new { InspectionEvidence = camera.Result?.InspectionEvidence,
                    ExternalResultEvidence = camera.Result?.ExternalResultEvidence, Decision = camera.Result?.Decision, HeightReference = reference })
                : failedExternalHeight is not null ? JsonSerializer.Serialize(new { ExternalResultEvidence = failedExternalHeight })
                // 2D 판정 불가(제품 측정 영역 픽셀 부족 · 제품이 시야를 끝까지 채움): 판정이 없으므로 이유와 픽셀 수만 남긴다. 결과 화면 이유 칸이 이 값을 읽는다.
                : notMeasurable && camera.PixelInspection is null && input?.ImageNotMeasurableReason is { } imageReason
                    ? JsonSerializer.Serialize(new { NotMeasurable = new { Reason = imageReason, input.MeasurablePixels, input.RequiredPixels, input.ProductCoverage } })
                : camera.Result is null ? previous?.ResultJson : camera.PixelInspection is null
                    ? JsonSerializer.Serialize(new { camera.Result.InspectionEvidence, camera.Result.ExternalResultEvidence, camera.Result.Decision })
                    : JsonSerializer.Serialize(new { camera.Result.InspectionEvidence, camera.Result.ExternalResultEvidence, camera.Result.Decision,
                        camera.Result.PoseMeasurement, camera.Result.TextReading }),
            Tick = previous?.Tick ?? tick,
            RuntimeGeneration = _activeGeneration, AcquisitionOrdinal = camera.CurrentAcquisitionId == acquisitionId ? camera.AcquisitionOrdinal : previous?.AcquisitionOrdinal,
            SequenceLocation = previous?.SequenceLocation ?? _acceptedSequenceCaptures.GetValueOrDefault((camera.Id, acquisitionId)),
            ContentLength = frame?.ContentLength, CameraRecipeId = camera.Result?.RecipeId ?? camera.CurrentRecipeId,
            CaptureOrigin = (camera.Result?.CaptureInput ?? camera.CaptureInput)?.Mode.ToString(),
            CaptureContextJson = (camera.Result?.CaptureInput ?? camera.CaptureInput) is { } captureInput ? JsonSerializer.Serialize(captureInput) : null,
            Unit = captureOnlyRaster ? null : height?.DeviationLimitMillimeters is not null || input?.HeightReference is not null
                || input?.IsRegisteredExternalHeight == true ? "mm" : input?.Frame.PixelFormat == "HeightMapFloat32LE" ? "LU" : null,
            HeightMapMeasurement = height,
            PoseMeasurement = camera.Result?.PoseMeasurement,
            TextReading = camera.Result?.TextReading,
            PixelInspectionCompletion = camera.PixelInspection is null ? null : camera.Result is null
                ? OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionCompletion.Pending : OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionCompletion.Completed,
            ExpectedMarkText = camera.PixelInspection?.Kind == OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionKind.Text ? camera.PixelInspection.ExpectedText : null,
            ImageSetId = frame?.ImageSetId, ImageSetItemIndex = frame?.ImageSetItemIndex, Truth = frame?.Truth,
            VerdictSource = captureOnlyRaster ? null : failedExternalHeight is not null ? "external" : notMeasurable ? "builtIn"
                : camera.Result is null ? previous?.VerdictSource : camera.Result.ExternalResultEvidence is not null ? "external"
                : camera.Result.ForcedDecision ? "forced" : camera.Result.InspectionEvidence is not null ? "builtIn" : "placeholder"
        };
        if (captured == previous) return;
        _captures[acquisitionId] = captured;
        var capturedSnapshot = new RunCaptureSnapshot(captured, _captureSnapshots.GetValueOrDefault(acquisitionId));
        _captureSnapshots[acquisitionId] = capturedSnapshot;
        _captureRevision++;
        if (previous?.Pixels is null && !capturedSnapshot.Pixels.IsDefaultOrEmpty)
            Volatile.Read(ref _liveCaptureMailbox)?.TryOffer(this, _active.RecipeId, _active.ProjectPath,
                _activeGeneration, _active.Id, capturedSnapshot);
    }

    private void Finish(string outcome)
    {
        if (_active is null) return;
        foreach (var capture in _captures.Values.Where(capture => capture.PixelInspectionCompletion == OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionCompletion.Pending).ToArray())
        {
            bool timedOut = capture.SequenceLocation is { } location && _last?.Sequences.Any(sequence => sequence.SequenceId == location.SequenceId
                && sequence.LastError?.Code == SequenceExecutionErrorCode.VisionResultTimedOut) == true;
            _captures[capture.AcquisitionId] = capture with { PixelInspectionCompletion = timedOut
                ? OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionCompletion.TimedOut : OpenVisionLab.Machine.Core.Devices.CameraPixelInspectionCompletion.Interrupted };
        }
        int fixedOk = Math.Max(0, (_last?.MaterialSupply?.FixedOkCycles ?? 0) - _fixedBaseOk), fixedNg = Math.Max(0, (_last?.MaterialSupply?.FixedNgCycles ?? 0) - _fixedBaseNg);
        if (_last is { } last && last.RuntimeGeneration == _activeGeneration)
            Volatile.Write(ref _lastTerminalRun, new(_active.Id, last.RuntimeGeneration,
                last.Sequences.ToImmutableArray(), last.Extensions));
        var fault = outcome == "Faulted" && _last is { } final && final.RuntimeGeneration == _activeGeneration
            ? final.Sequences.FirstOrDefault(sequence => _sequenceIds.Contains(sequence.SequenceId) && sequence.Status == SequenceExecutionStatus.Faulted)?.LastError
            : null;
        var cylinderStop = _cylinderStop is { } stop && fault is not null && fault.SequenceId == stop.SequenceId
            && fault.StepId == stop.StepId ? stop : null;
        if (cylinderStop is not null && Volatile.Read(ref _cylinderResetObservations) is { } observations)
        {
            var recovery = new TaskCompletionSource<CylinderStopSignals?>(TaskCreationOptions.RunContinuationsAsynchronously);
            observations.Add(cylinderStop, recovery.Task);
            _pendingCylinderReset = (_active.Id, recovery);
        }
        var record = _active with
        {
            Outcome = outcome, EndedAtUtc = DateTimeOffset.UtcNow, EndedSimulationSeconds = _last?.SimulationTime.TotalSeconds ?? _active.StartedSimulationSeconds,
            ActualFeedCount = _last is { MaterialSupply: { } supply } snapshot && snapshot.RuntimeGeneration == _activeGeneration
                ? checked((int)(supply.SuccessfulFeedCount - _startingFeedCount)) : null,
            Products = _products.Values.ToArray(), Captures = _captures.Values.ToArray(),
            FinalProductLedger = CaptureFinalProductLedger(outcome),
            CylinderStop = cylinderStop,
            ExtensionData = _executionOptionRecording?.CreateExtensionData(_executionOptionEvents),
            FixedCycleOk = fixedOk > 0 ? fixedOk : null,
            FixedCycleNg = fixedNg > 0 ? fixedNg : null,
            Scope = string.Join(", ", _sequenceIds),
            FaultSequenceId = fault?.StepId is { Length: > 0 } ? fault.SequenceId : null,
            FaultStepId = fault?.StepId is { Length: > 0 } ? fault.StepId : null,
            HeightAcquisitionFault = fault?.ContextError?.HeightAcquisitionFault,
            Faults = _last?.Sequences.Where(sequence => _sequenceIds.Contains(sequence.SequenceId) && sequence.Status == SequenceExecutionStatus.Faulted).Select(sequence => sequence.LastError?.Message ?? sequence.LastError?.Code.ToString() ?? "Faulted").ToArray() ?? []
        };
        _completed.Writer.TryWrite(_details?.Finish(record, _last) ?? record);
        _details = null;
        _active = null;
        _executionOptionEvents = null;
        _executionOptionRecording = null;
        ClearSequenceCaptureLocations();
        _manual = false;
        Volatile.Write(ref _activeCaptures, null);
        _captureSnapshots.Clear();
    }

    private RunFinalProductLedger CaptureFinalProductLedger(string outcome)
    {
        if (outcome is not ("Completed" or "Faulted") || _last is not { TracksUnitMaterial: true } final
            || final.RuntimeGeneration != _activeGeneration || final.UnitMaterialSlots.Count == 0)
            return new([], [], [], IsObserved: false);

        var products = _products.Values.Where(product => product.IdentityKind == "Instance")
            .Select(product => product.Id).ToHashSet(StringComparer.Ordinal);
        var exits = _products.Values.Where(product => product.IdentityKind == "Instance" && product.State == "Exited"
            && !_previousMaterialProducts.Contains(product.Id)).Select(product => product.Id).ToArray();
        var locations = final.UnitMaterialSlots.Where(slot => slot.State is "Empty" or "Occupied")
            .Select(slot => new RunFinalProductLocation(slot.UnitId, true,
                slot.InstanceId is { } id && !_previousMaterialProducts.Contains(id) ? [id] : []))
            .Concat(final.MaterialPositions.Where(position => !position.IsExit)
                .Select(position => new RunFinalProductLocation(position.Id, false,
                    position.Occupants.OfType<string>().Where(id => !_previousMaterialProducts.Contains(id)).Distinct().ToArray())))
            .ToArray();
        products.UnionWith(exits);
        foreach (var location in locations) products.UnionWith(location.ProductIds);
        products.ExceptWith(_previousMaterialProducts);
        return new(products.ToArray(), locations, exits);
    }
}
