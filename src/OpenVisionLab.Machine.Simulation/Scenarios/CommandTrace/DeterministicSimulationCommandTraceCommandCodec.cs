using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Axis;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Simulation.Scenarios;

/// <summary>
/// Owns the deterministic trace command argument codec. It translates the
/// existing command types to portable arguments and reconstructs them without
/// depending on an engine, trace package, or UI owner.
/// </summary>
internal static class DeterministicSimulationCommandTraceCommandCodec
{
    internal static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private static readonly JsonElement EmptyArguments =
        JsonSerializer.SerializeToElement(new { }, JsonOptions);

    internal static bool TrySerializeArguments(
        SimulationCommand command,
        out JsonElement arguments,
        out string? replayabilityReason)
    {
        ArgumentNullException.ThrowIfNull(command);

        replayabilityReason = null;
        switch (command)
        {
            case PauseCommand:
            case StepCommand:
            case ResetCommand:
                arguments = EmptyArguments;
                return true;

            case SetSimulationTimeScaleCommand speed:
                arguments = Serialize(new { timeScale = FormatDouble(speed.TimeScale) });
                return true;

            case FastForwardCommand fastForward:
                arguments = Serialize(new { tickBudget = fastForward.TickBudget });
                return true;

            case PlayCommand:
            case StartManualControlCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "Real-time control entry depends on wall-clock scheduling and is not replayable.";
                return false;

            case MoveAbsoluteCommand moveAbsolute:
                arguments = Serialize(new
                {
                    axisId = moveAbsolute.AxisId,
                    targetPosition = FormatDouble(moveAbsolute.TargetPosition)
                });
                return true;

            case MoveAxesAbsoluteCommand moveAxes:
                arguments = Serialize(new
                {
                    targets = moveAxes.Targets.Select(target => new
                    {
                        axisId = target.AxisId,
                        targetPosition = FormatDouble(target.TargetPosition)
                    })
                });
                return true;

            case MoveRelativeCommand moveRelative:
                arguments = Serialize(new
                {
                    axisId = moveRelative.AxisId,
                    distance = FormatDouble(moveRelative.Distance)
                });
                return true;

            case MoveVelocityCommand moveVelocity:
                arguments = Serialize(new
                {
                    axisId = moveVelocity.AxisId,
                    velocity = FormatDouble(moveVelocity.Velocity)
                });
                return true;

            case HomeAxisCommand home:
                arguments = Serialize(new { axisId = home.AxisId });
                return true;

            case JogAxisCommand jog:
                arguments = Serialize(new
                {
                    axisId = jog.AxisId,
                    direction = jog.Direction
                });
                return true;

            case StopAxisCommand stopAxis:
                arguments = Serialize(new { axisId = stopAxis.AxisId });
                return true;

            case StopAxesCommand stopAxes:
                arguments = Serialize(new { axisIds = stopAxes.AxisIds });
                return true;

            case SetAxisPositionForceCommand positionForce:
                arguments = Serialize(new
                {
                    axisId = positionForce.AxisId,
                    forcedPositionMm = positionForce.ForcedPositionMm is { } forcedMm ? FormatDouble(forcedMm) : null
                });
                return true;

            case SetVirtualInputCommand input:
                arguments = Serialize(new
                {
                    channelId = input.ChannelId,
                    value = input.Value
                });
                return true;

            case SetVirtualInputForceCommand inputForce:
                arguments = Serialize(new
                {
                    channelId = inputForce.ChannelId,
                    forcedValue = inputForce.ForcedValue
                });
                return true;

            case SetDigitalSensorForceCommand sensorForce:
                arguments = Serialize(new
                {
                    sensorId = sensorForce.SensorId,
                    forcedValue = sensorForce.ForcedValue
                });
                return true;

            case SetCylinderCommand cylinder:
                arguments = Serialize(new
                {
                    cylinderId = cylinder.CylinderId,
                    extend = cylinder.Extend
                });
                return true;

            case SetConveyorCommand conveyor:
                arguments = Serialize(new
                {
                    conveyorId = conveyor.ConveyorId,
                    running = conveyor.Running,
                    direction = conveyor.Direction
                });
                return true;

            case StartSequenceCommand startSequence:
                arguments = Serialize(new { sequenceId = startSequence.SequenceId });
                return true;

            case AbortSequenceCommand abortSequence:
                arguments = Serialize(new { sequenceId = abortSequence.SequenceId });
                return true;

            case RetrySequenceCommand retrySequence:
                arguments = Serialize(new { sequenceId = retrySequence.SequenceId });
                return true;

            case StepSequenceCommand stepSequence:
                arguments = Serialize(new { sequenceId = stepSequence.SequenceId });
                return true;

            case SetSequenceBreakpointCommand breakpoint:
                arguments = Serialize(new
                {
                    sequenceId = breakpoint.SequenceId,
                    stepId = breakpoint.StepId,
                    isEnabled = breakpoint.IsEnabled
                });
                return true;

            case StartAutomaticRunCommand automatic:
                // 촬영 조건은 기본 조건이 아닐 때만 쓴다. 그래야 기존 기록 파일 바이트가 그대로다.
                var automaticArguments = new Dictionary<string, object?>
                {
                    ["beginRealTime"] = automatic.BeginRealTime,
                    ["waitForExternalResult"] = automatic.WaitForExternalResult,
                    ["ngSampleOverride"] = automatic.NgSampleOverride,
                    ["ngSampleCameraId"] = automatic.NgSampleCameraId
                };
                if (automatic.FeedCountOverride is { } feedCount) automaticArguments["feedCountOverride"] = feedCount;
                if (automatic.RepeatOverride is { } repeat) automaticArguments["repeatOverride"] = repeat;
                if (automatic.ExecutionOptions is { } options && !SimulationCommandTraceCodecs.WriteOptions(options, automaticArguments))
                {
                    arguments = Serialize(automaticArguments);
                    replayabilityReason = "Automatic run options require their command trace codec.";
                    return false;
                }

                if (automatic.CaptureCondition is { } captureCondition && !IsDefaultCaptureCondition(captureCondition))
                {
                    automaticArguments["captureCondition"] = new
                    {
                        wpDx = FormatDouble(captureCondition.WpDx),
                        wpDz = FormatDouble(captureCondition.WpDz),
                        yaw = FormatDouble(captureCondition.Yaw),
                        tilt = FormatDouble(captureCondition.Tilt),
                        axisErr = FormatDouble(captureCondition.AxisErr),
                        shake = FormatDouble(captureCondition.Shake),
                        gain = FormatDouble(captureCondition.Gain),
                        noise = FormatDouble(captureCondition.Noise),
                        blur = FormatDouble(captureCondition.Blur)
                    };
                }

                arguments = Serialize(automaticArguments);
                if (automatic.WaitForExternalResult)
                {
                    replayabilityReason =
                        "Automatic external inspection depends on preflighted frame input and a live consumer; it is not replayable.";
                    return false;
                }

                if (automatic.BeginRealTime)
                {
                    replayabilityReason =
                        "Automatic real-time start depends on wall-clock scheduling and is not replayable.";
                    return false;
                }

                return true;

            case ConfigureAxesCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "Axis configuration is runtime setup and must be supplied before replay.";
                return false;

            case ConfigureRuntimeCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "Runtime configuration is setup data and must be supplied before replay.";
                return false;

            case TriggerVirtualCameraCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "Camera frame evidence is an external acquisition input and is not replayable by this trace.";
                return false;

            case ApplyExternalInspectionResultCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "An external inspection Result is validated file input and is not replayable by this trace.";
                return false;

            case ApplyGeneratedImageCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "A generated image is external generator output and is not replayable by this trace.";
                return false;

            case ArmAutomaticExternalInspectionCommand:
                arguments = EmptyArguments;
                replayabilityReason =
                    "Automatic external inspection source metadata is preflighted file input and is not replayable by this trace.";
                return false;

            default:
                if (SimulationCommandTraceCodecs.TrySerialize(command, out arguments)) return true;
                arguments = EmptyArguments;
                replayabilityReason =
                    $"Command '{command.GetType().Name}' is outside the paused deterministic replay contract.";
                return false;
        }
    }

    internal static bool TryCreateCommand(
        string commandType,
        JsonElement arguments,
        out SimulationCommand? command,
        out string? error)
    {
        command = null;
        error = null;
        try
        {
            command = CreateCommand(commandType, arguments);
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or FormatException or InvalidOperationException or
            KeyNotFoundException or JsonException or OverflowException)
        {
            error = $"Command '{commandType}' arguments are invalid: {exception.Message}";
            return false;
        }
    }

    private static SimulationCommand CreateCommand(
        string commandType,
        JsonElement arguments) =>
        commandType switch
        {
            nameof(SetSimulationTimeScaleCommand) => new SetSimulationTimeScaleCommand(RequiredDouble(arguments, "timeScale")),
            nameof(PauseCommand) => new PauseCommand(),
            nameof(FastForwardCommand) => new FastForwardCommand(
                RequiredPositiveInt(arguments, "tickBudget")),
            nameof(StepCommand) => new StepCommand(),
            nameof(ResetCommand) => new ResetCommand(),
            nameof(StartManualControlCommand) => new StartManualControlCommand(),
            nameof(MoveAbsoluteCommand) => new MoveAbsoluteCommand(
                RequiredString(arguments, "axisId"),
                RequiredDouble(arguments, "targetPosition")),
            nameof(MoveAxesAbsoluteCommand) => new MoveAxesAbsoluteCommand(
                RequiredArray(arguments, "targets")
                    .Select(item => new AxisMoveTarget(
                        RequiredString(item, "axisId"),
                        RequiredDouble(item, "targetPosition")))),
            nameof(MoveRelativeCommand) => new MoveRelativeCommand(
                RequiredString(arguments, "axisId"),
                RequiredDouble(arguments, "distance")),
            nameof(MoveVelocityCommand) => new MoveVelocityCommand(
                RequiredString(arguments, "axisId"),
                RequiredDouble(arguments, "velocity")),
            nameof(HomeAxisCommand) => new HomeAxisCommand(
                RequiredString(arguments, "axisId")),
            nameof(JogAxisCommand) => new JogAxisCommand(
                RequiredString(arguments, "axisId"),
                RequiredEnum<AxisJogDirection>(arguments, "direction")),
            nameof(StopAxisCommand) => new StopAxisCommand(
                RequiredString(arguments, "axisId")),
            nameof(StopAxesCommand) => new StopAxesCommand(
                RequiredArray(arguments, "axisIds").Select(item =>
                    item.GetString() ?? throw new JsonException("Axis id is required."))),
            nameof(SetAxisPositionForceCommand) => new SetAxisPositionForceCommand(
                RequiredString(arguments, "axisId"),
                NullableDouble(arguments, "forcedPositionMm")),
            nameof(SetVirtualInputCommand) => new SetVirtualInputCommand(
                RequiredString(arguments, "channelId"),
                RequiredBoolean(arguments, "value")),
            nameof(SetVirtualInputForceCommand) => new SetVirtualInputForceCommand(
                RequiredString(arguments, "channelId"),
                NullableBoolean(arguments, "forcedValue")),
            nameof(SetDigitalSensorForceCommand) => new SetDigitalSensorForceCommand(
                RequiredString(arguments, "sensorId"),
                NullableBoolean(arguments, "forcedValue")),
            nameof(SetCylinderCommand) => new SetCylinderCommand(
                RequiredString(arguments, "cylinderId"),
                RequiredBoolean(arguments, "extend")),
            nameof(SetConveyorCommand) => new SetConveyorCommand(
                RequiredString(arguments, "conveyorId"),
                RequiredBoolean(arguments, "running"),
                RequiredEnum<ConveyorDirection>(arguments, "direction")),
            nameof(StartSequenceCommand) => new StartSequenceCommand(
                RequiredString(arguments, "sequenceId")),
            nameof(AbortSequenceCommand) => new AbortSequenceCommand(
                RequiredString(arguments, "sequenceId")),
            nameof(RetrySequenceCommand) => new RetrySequenceCommand(
                RequiredString(arguments, "sequenceId")),
            nameof(StepSequenceCommand) => new StepSequenceCommand(
                RequiredString(arguments, "sequenceId")),
            nameof(SetSequenceBreakpointCommand) => new SetSequenceBreakpointCommand(
                RequiredString(arguments, "sequenceId"),
                RequiredString(arguments, "stepId"),
                RequiredBoolean(arguments, "isEnabled")),
            nameof(StartAutomaticRunCommand) => new StartAutomaticRunCommand(
                RequiredBoolean(arguments, "beginRealTime"),
                OptionalBoolean(arguments, "waitForExternalResult"),
                feedCountOverride: OptionalInt(arguments, "feedCountOverride"),
                repeatOverride: OptionalNullableBoolean(arguments, "repeatOverride"),
                ngSampleOverride: OptionalBoolean(arguments, "ngSampleOverride"),
                ngSampleCameraId: OptionalString(arguments, "ngSampleCameraId"),
                captureCondition: OptionalCaptureCondition(arguments))
            {
                ExecutionOptions = SimulationCommandTraceCodecs.ReadOptions(arguments)
            },
            _ => SimulationCommandTraceCodecs.Create(commandType, arguments) ?? throw new InvalidOperationException(
                $"Command '{commandType}' is not supported by the replay factory.")
        };

    internal static JsonElement Serialize(object value) =>
        JsonSerializer.SerializeToElement(value, JsonOptions);

    private static JsonElement RequiredProperty(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty(name, out var value))
        {
            throw new JsonException($"Argument '{name}' is required.");
        }

        return value;
    }

    internal static string RequiredString(JsonElement arguments, string name)
    {
        var value = RequiredProperty(arguments, name);
        return value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw new JsonException($"Argument '{name}' must be a non-empty string.");
    }

    private static bool RequiredBoolean(JsonElement arguments, string name) =>
        RequiredProperty(arguments, name).ValueKind == JsonValueKind.True
            ? true
            : RequiredProperty(arguments, name).ValueKind == JsonValueKind.False
                ? false
                : throw new JsonException($"Argument '{name}' must be a Boolean.");

    private static int? OptionalInt(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : throw new JsonException($"Argument '{name}' must be an integer.");
    }

    private static bool? OptionalNullableBoolean(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out _) ? NullableBoolean(arguments, name) : null;

    internal static bool? NullableBoolean(JsonElement arguments, string name)
    {
        var value = RequiredProperty(arguments, name);
        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException($"Argument '{name}' must be a nullable Boolean.")
        };
    }

    private static string? OptionalString(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw new JsonException($"Argument '{name}' must be a string.");
    }

    private static bool IsDefaultCaptureCondition(CaptureConditionValues c) =>
        c.WpDx == 0 && c.WpDz == 0 && c.Yaw == 0 && c.Tilt == 0 && c.AxisErr == 0
        && c.Shake == 0 && c.Gain == 1 && c.Noise == 2 && c.Blur == 0;

    private static CaptureConditionValues? OptionalCaptureCondition(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty("captureCondition", out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return new CaptureConditionValues
        {
            WpDx = RequiredDouble(value, "wpDx"),
            WpDz = RequiredDouble(value, "wpDz"),
            Yaw = RequiredDouble(value, "yaw"),
            Tilt = RequiredDouble(value, "tilt"),
            AxisErr = RequiredDouble(value, "axisErr"),
            Shake = RequiredDouble(value, "shake"),
            Gain = RequiredDouble(value, "gain"),
            Noise = RequiredDouble(value, "noise"),
            Blur = RequiredDouble(value, "blur")
        };
    }

    private static bool OptionalBoolean(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object
            || !arguments.TryGetProperty(name, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException($"Argument '{name}' must be a Boolean.")
        };
    }

    private static double RequiredDouble(JsonElement arguments, string name)
    {
        var value = RequiredString(arguments, name);
        return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    internal static double? NullableDouble(JsonElement arguments, string name) =>
        RequiredProperty(arguments, name).ValueKind == JsonValueKind.Null
            ? null
            : RequiredDouble(arguments, name);

    private static int RequiredPositiveInt(JsonElement arguments, string name)
    {
        var value = RequiredProperty(arguments, name);
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var parsed)
            || parsed <= 0)
        {
            throw new JsonException($"Argument '{name}' must be a positive integer.");
        }

        return parsed;
    }

    internal static TEnum RequiredEnum<TEnum>(JsonElement arguments, string name)
        where TEnum : struct, Enum =>
        Enum.Parse<TEnum>(RequiredString(arguments, name), ignoreCase: true);

    private static JsonElement.ArrayEnumerator RequiredArray(
        JsonElement arguments,
        string name)
    {
        var value = RequiredProperty(arguments, name);
        return value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : throw new JsonException($"Argument '{name}' must be an array.");
    }

    private static string FormatDouble(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    private static JsonSerializerOptions CreateJsonOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}
