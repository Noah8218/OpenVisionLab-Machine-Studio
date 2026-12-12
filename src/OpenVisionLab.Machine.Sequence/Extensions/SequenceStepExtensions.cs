using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Sequence.Runtime;

namespace OpenVisionLab.Machine.Sequence.Extensions;

public interface IWaitSignalExtension
{
    IWaitSignalCondition Compile(SequenceStepCompileContext context, WaitSignalStep step);
    object CreateEditor(SequenceStepDefinition source, Action changed);
}

public interface IWaitSignalCondition
{
    bool Reads(string signalId);
    bool Reserves(string signalId);
    SequenceExecutionResult? Tick(WaitSignalStep step, ISequenceStepExecution execution, ISequenceRuntimeContext context);
}

/// <summary>
/// 역할: 코어 컴파일러 · 실행기가 직접 알지 못하는 단계 종류 하나를 맡는다. 확장 모듈이 등록한다.
/// 컴파일러는 자기 switch에 없는 단계 종류를 여기서 찾는다. 찾은 처리기는 <see cref="ExtensionSequenceStep"/>을 만들어야 실행기가 틱마다 부른다.
/// </summary>
public interface ISequenceStepHandler
{
    /// <summary>맡는 단계 종류. 모듈 종류는 OpenEnum&lt;SequenceStepAction&gt;.Of("이름")으로 얻는다.</summary>
    SequenceStepAction Action { get; }

    /// <summary>원본 단계를 컴파일한다. 오류는 <paramref name="context"/>에 더하고 null을 돌려준다.</summary>
    CompiledSequenceStep? Compile(SequenceStepCompileContext context);
}

/// <summary>처리기가 원본 단계를 컴파일할 때 쓰는 값과 코어 검증 도구. 오류는 컴파일러의 오류 목록에 바로 더해진다.</summary>
public sealed class SequenceStepCompileContext
{
    private readonly List<SequenceCompilationError> _errors;

    internal SequenceStepCompileContext(SequenceStepDefinition source, string name, string? unitId, string? nextStepId,
        string? errorStepId, string? failureStepId, SequenceCompilationTargets? targets, List<SequenceCompilationError> errors)
    {
        Source = source;
        Name = name;
        UnitId = unitId;
        NextStepId = nextStepId;
        ErrorStepId = errorStepId;
        FailureStepId = failureStepId;
        Targets = targets;
        _errors = errors;
    }

    public SequenceStepDefinition Source { get; }
    public string Name { get; }
    public string? UnitId { get; }
    public string? NextStepId { get; }
    public string? ErrorStepId { get; }
    public string? FailureStepId { get; }
    public SequenceCompilationTargets? Targets { get; }

    /// <summary>지금까지 더해진 오류 수. 처리기가 자기 검증에서 새 오류가 생겼는지 비교할 때 쓴다.</summary>
    public int ErrorCount => _errors.Count;

    public bool IsDigitalInput(string id) => Targets is null
        || Targets.TryGetChannelKind(id, out var kind) && kind == Core.Channels.ChannelKind.DigitalInput;

    public string? RequireTarget() => SequenceCompiler.RequireTarget(Source, _errors);
    public void ValidateCamera(string cameraId) => SequenceCompiler.ValidateCamera(Source.Id, cameraId, Targets, _errors);
    public void ValidateNoTimeout() => SequenceCompiler.ValidateNoTimeout(Source, _errors);
    public TimeSpan? ParseWaitTimeout() => SequenceCompiler.ParseWaitTimeout(Source, _errors);
    public TimeSpan? ParsePositiveTimeout() => SequenceCompiler.ParsePositiveTimeout(Source, _errors);

    public void AddError(SequenceCompilationErrorCode code, string message, string? userMessageKey = null) =>
        _errors.Add(new SequenceCompilationError(code, Source.Id, message) { UserMessageKey = userMessageKey });
}

/// <summary>
/// 처리기가 만드는 컴파일된 단계의 바탕. 실행기는 틱마다 <see cref="Tick"/>을 부르고, 단계는 <see cref="ISequenceStepExecution"/>으로 진행 · 대기 · 실패를 돌려준다.
/// </summary>
public abstract record ExtensionSequenceStep(string Id, string Name, string? NextStepId, string? ErrorStepId, TimeSpan Timeout)
    : CompiledSequenceStep(Id, Name, NextStepId, ErrorStepId, Timeout)
{
    /// <summary>NG 등 다른 갈래로 갈 수 있으면 그 단계 ID. 상호 대기 추적처럼 단계 그래프를 따라가는 코드가 쓴다.</summary>
    [JsonIgnore]
    public virtual string? BranchStepId => null;

    public abstract SequenceExecutionResult Tick(ISequenceStepExecution execution, ISequenceRuntimeContext context);
}

/// <summary>
/// 확장 단계가 현재 실행 프레임에서 쓸 수 있는 실행기 기능. 한 틱 동안만 유효하다(보관하지 않는다).
/// 상태 칸(<see cref="GetState{T}"/>)은 실행 프레임(하위 시퀀스 호출 단위)마다 따로 있고 프레임이 끝나면 사라진다. 단계를 넘어가도 지워지지 않으므로 키에 단계 ID를 넣거나 직접 지운다.
/// </summary>
public interface ISequenceStepExecution
{
    /// <summary>이 단계에 머문 시간(이번 틱 포함).</summary>
    TimeSpan ElapsedInStep { get; }

    /// <summary>이 단계에 들어온 첫 틱이면 true.</summary>
    bool IsFirstTick { get; }

    /// <summary>단계가 출력 · 이동 같은 동작을 이미 요청했는지 표시한다. 단계를 넘어가거나 오류 경로로 가면 실행기가 false로 되돌린다.</summary>
    bool ActionIssued { get; set; }

    bool TryGetCameraAcquisition(string cameraId, out string acquisitionId);

    T? GetState<T>(string key);
    void SetState<T>(string key, T value);
    void RemoveState(string key);

    /// <summary>다음 단계(NextStepId)로 간다.</summary>
    SequenceExecutionResult Advance(CompiledSequenceStep step);

    /// <summary>지정한 단계로 간다(갈래 · 되돌아가기).</summary>
    SequenceExecutionResult AdvanceTo(CompiledSequenceStep step, string? nextStepId);

    /// <summary>이 단계에 머문다. 단계 제한 시간을 넘기면 시간 초과로 오류 경로에 간다.</summary>
    SequenceExecutionResult Wait(CompiledSequenceStep step);

    /// <summary>오류 경로(ErrorStepId)가 있으면 그리로, 없으면 시퀀스를 멈춘다.</summary>
    SequenceExecutionResult RouteOrFault(CompiledSequenceStep step, SequenceExecutionErrorCode code, string message, SequenceContextError? detail = null);
}

/// <summary>
/// 컴파일러가 현재 구성에서 사용할 수 있는 모듈의 단계 처리기를 찾는다.
/// 앱은 모듈을 올린 뒤 <see cref="Use"/>로 모듈 처리기를 더한다(MachineModules.Use). 같은 종류는 먼저 있는 처리기가 맡는다.
/// </summary>
public static class SequenceStepHandlers
{
    // These optional fields predate module-specific actions. Never downgrade them to a plain wait.
    private static readonly string[] WaitOptionKeys = ["additionalSignalId", "interlockSignalId", "resetSignalId"];

    public static IWaitSignalExtension? WaitSignal { get; set; }

    public static bool RequiresWaitExtension(Core.Projects.MachineProjectDocument project) =>
        WaitSignal is null && project.Sequences.Any(sequence => sequence.Steps.Any(HasWaitOptions));

    public static bool RequiresWaitExtension(IEnumerable<CompiledSequence> sequences) =>
        sequences.Any(sequence => sequence.Steps.Any(step => step is WaitSignalStep wait
            && (wait.MissingExtension || wait.Condition is not null && WaitSignal is null)));

    internal static bool HasWaitOptions(SequenceStepDefinition source) =>
        source.ExtensionData is { } data && WaitOptionKeys.Any(key =>
            data.TryGetValue(key, out var value) && value.ValueKind != System.Text.Json.JsonValueKind.Null);

    internal static void ClearWaitOptions(SequenceStepDefinition source)
    {
        if (WaitSignal is null || source.ExtensionData is not { } data) return;
        foreach (var key in WaitOptionKeys) data.Remove(key);
    }

    private static IReadOnlyDictionary<SequenceStepAction, ISequenceStepHandler> _current = Build(Array.Empty<ISequenceStepHandler>());

    public static void Use(IEnumerable<ISequenceStepHandler> moduleHandlers)
    {
        ArgumentNullException.ThrowIfNull(moduleHandlers);
        Volatile.Write(ref _current, Build(moduleHandlers));
    }

    public static bool TryGet(SequenceStepAction action, out ISequenceStepHandler handler) =>
        Volatile.Read(ref _current).TryGetValue(action, out handler!);

    private static IReadOnlyDictionary<SequenceStepAction, ISequenceStepHandler> Build(IEnumerable<ISequenceStepHandler> moduleHandlers)
    {
        var handlers = new Dictionary<SequenceStepAction, ISequenceStepHandler>();
        foreach (var handler in moduleHandlers)
            handlers.TryAdd(handler.Action, handler);
        return handlers;
    }
}
