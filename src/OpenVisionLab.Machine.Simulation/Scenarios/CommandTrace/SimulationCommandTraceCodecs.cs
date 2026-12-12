using System.Text.Json;
using OpenVisionLab.Machine.Simulation.Commands;

namespace OpenVisionLab.Machine.Simulation.Scenarios;

public interface ISimulationCommandTraceCodec
{
    bool TrySerialize(SimulationCommand command, out JsonElement arguments);
    SimulationCommand? Create(string commandType, JsonElement arguments);
    bool WriteOptions(object options, IDictionary<string, object?> arguments);
    object? ReadOptions(JsonElement arguments);
}

public static class SimulationCommandTraceCodecs
{
    private static ISimulationCommandTraceCodec[] _codecs = [];
    private static readonly HashSet<string> StandardAutomaticArguments = new(StringComparer.Ordinal)
    {
        "beginRealTime", "waitForExternalResult", "ngSampleOverride", "ngSampleCameraId", "feedCountOverride",
        "repeatOverride", "captureCondition"
    };

    public static void Use(IEnumerable<ISimulationCommandTraceCodec> codecs) => _codecs = codecs.ToArray();

    internal static bool TrySerialize(SimulationCommand command, out JsonElement arguments)
    {
        foreach (var codec in _codecs)
            if (codec.TrySerialize(command, out arguments)) return true;
        arguments = default;
        return false;
    }

    internal static SimulationCommand? Create(string commandType, JsonElement arguments)
    {
        foreach (var codec in _codecs)
            if (codec.Create(commandType, arguments) is { } command) return command;
        return null;
    }

    internal static bool WriteOptions(object options, IDictionary<string, object?> arguments)
    {
        foreach (var codec in _codecs)
            if (codec.WriteOptions(options, arguments)) return true;
        return false;
    }

    internal static object? ReadOptions(JsonElement arguments)
    {
        foreach (var codec in _codecs)
            if (codec.ReadOptions(arguments) is { } options) return options;
        if (arguments.EnumerateObject().Any(item => !StandardAutomaticArguments.Contains(item.Name) && item.Value.ValueKind != JsonValueKind.Null))
            throw new JsonException("Automatic run options require their command trace codec.");
        return null;
    }
}
