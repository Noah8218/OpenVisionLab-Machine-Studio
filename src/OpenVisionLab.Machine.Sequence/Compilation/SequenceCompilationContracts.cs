using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Channels;

namespace OpenVisionLab.Machine.Sequence.Compilation;

public enum SequenceCompilationErrorCode
{
    DefinitionRequired,
    SequenceIdRequired,
    NoSteps,
    StepIdRequired,
    DuplicateStepId,
    UnsupportedAction,
    TargetIdRequired,
    UnexpectedTargetId,
    UnexpectedWorkpieceComponentId,
    InvalidBooleanParameter,
    InvalidNumericParameter,
    UnexpectedParameter,
    InvalidTimeout,
    WorkpieceComponentIdRequired,
    InvalidWatchdogTimeout,
    UnknownSubsequence,
    SubsequenceCycle,
    NextStepNotFound,
    ErrorStepNotFound,
    MissingSuccessor,
    CompleteStepHasTransition,
    UnknownSignal,
    InvalidSignalKind,
    UnknownAxis,
    UnknownCamera,
    UnknownWorkpieceComponent,
    RecipeIdRequired,
    FailureStepRequired,
    FailureStepNotFound,
    FailureStepNotAllowed,
    ExpectedTargetIdRequired,
    ExpectedStateRequired
}

public sealed record SequenceCompilationError(
    SequenceCompilationErrorCode Code,
    string? StepId,
    string Message)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UserMessageKey { get; init; }
}

public sealed record SequenceCompositionError(
    SequenceCompilationErrorCode Code,
    string SequenceId,
    string? StepId,
    string Message);

public sealed class SequenceCompilationResult
{
    internal SequenceCompilationResult(
        CompiledSequence? sequence,
        IReadOnlyList<SequenceCompilationError> errors)
    {
        Sequence = sequence;
        Errors = errors;
    }

    public bool IsSuccess => Sequence is not null && Errors.Count == 0;

    public CompiledSequence? Sequence { get; }

    public IReadOnlyList<SequenceCompilationError> Errors { get; }
}

public sealed class SequenceCompilationTargets
{
    private readonly IReadOnlyDictionary<string, ChannelKind> _channels;
    private readonly HashSet<string> _axisIds;
    private readonly HashSet<string> _cameraIds;
    private readonly HashSet<string> _sequenceIds;
    private readonly HashSet<string> _workpieceComponentIds;
    private readonly HashSet<string> _unitIds;
    private readonly HashSet<string> _conveyorIds;
    private readonly IReadOnlyDictionary<string, string> _exitPositionUnits;
    private readonly IReadOnlyDictionary<string, string> _feedPositionUnits;
    private readonly HashSet<string> _responselessSignalIds;

    public SequenceCompilationTargets(
        IReadOnlyDictionary<string, ChannelKind> channels,
        IEnumerable<string> axisIds)
        : this(channels, axisIds, Array.Empty<string>(), Array.Empty<string>())
    {
    }

    public SequenceCompilationTargets(
        IReadOnlyDictionary<string, ChannelKind> channels,
        IEnumerable<string> axisIds,
        IEnumerable<string> cameraIds)
        : this(channels, axisIds, cameraIds, Array.Empty<string>())
    {
    }

    public SequenceCompilationTargets(
        IReadOnlyDictionary<string, ChannelKind> channels,
        IEnumerable<string> axisIds,
        IEnumerable<string> cameraIds,
        IEnumerable<string> sequenceIds,
        IEnumerable<string>? workpieceComponentIds = null,
        IEnumerable<string>? unitIds = null,
        IEnumerable<string>? conveyorIds = null,
        IReadOnlyDictionary<string, string>? exitPositionUnits = null,
        IEnumerable<string>? responselessSignalIds = null,
        IReadOnlyDictionary<string, string>? feedPositionUnits = null)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(axisIds);
        ArgumentNullException.ThrowIfNull(cameraIds);
        ArgumentNullException.ThrowIfNull(sequenceIds);

        _channels = new Dictionary<string, ChannelKind>(channels, StringComparer.Ordinal);
        _axisIds = new HashSet<string>(axisIds, StringComparer.Ordinal);
        _cameraIds = new HashSet<string>(cameraIds, StringComparer.Ordinal);
        _sequenceIds = new HashSet<string>(sequenceIds, StringComparer.Ordinal);
        _unitIds = new HashSet<string>(unitIds ?? [], StringComparer.Ordinal);
        _conveyorIds = new HashSet<string>(conveyorIds ?? [], StringComparer.Ordinal);
        _responselessSignalIds = new HashSet<string>(responselessSignalIds ?? [], StringComparer.Ordinal);
        _exitPositionUnits = new Dictionary<string, string>(exitPositionUnits ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        _feedPositionUnits = new Dictionary<string, string>(feedPositionUnits ?? new Dictionary<string, string>(), StringComparer.Ordinal);
        _workpieceComponentIds = workpieceComponentIds is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(workpieceComponentIds, StringComparer.Ordinal);
    }

    internal bool TryGetChannelKind(string id, out ChannelKind kind)
    {
        return _channels.TryGetValue(id, out kind);
    }

    internal bool ContainsAxis(string id)
    {
        return _axisIds.Contains(id);
    }

    internal bool ContainsCamera(string id)
    {
        return _cameraIds.Contains(id);
    }

    internal bool ContainsSequence(string id)
    {
        return _sequenceIds.Contains(id);
    }

    internal bool ContainsUnit(string id) => _unitIds.Contains(id);
    internal bool ContainsConveyor(string id) => _conveyorIds.Contains(id);
    // 컨베이어 구동 명령처럼 응답 신호가 없는 출력: SetSignal 응답 대기(타임아웃)를 쓸 수 없다.
    internal bool IsResponselessSignal(string id) => _responselessSignalIds.Contains(id);
    internal bool ContainsExitPosition(string id, string unitId) => _exitPositionUnits.TryGetValue(id, out var owner) && owner == unitId;
    internal bool ContainsFeedPosition(string id, string unitId) => _feedPositionUnits.TryGetValue(id, out var owner) && owner == unitId;

    internal bool ContainsWorkpieceComponent(string id)
    {
        return _workpieceComponentIds.Contains(id);
    }
}
