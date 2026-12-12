using System.IO;
using System.Reflection;

[assembly: AssemblyMetadata("OpenVisionLab.LiveCaptureFolder.Protocol", "OpenVisionLab.LiveCaptureFolder.Protocol.1")]

namespace OpenVisionLab.MachineStudio.Model;

/// <summary>Explicit process-scoped launch contract. Nothing is persisted in Studio settings.</summary>
internal sealed record LiveFolderLaunch(string ProjectPath, string CameraId, string Destination, string Nonce, bool Korean)
{
    internal const string Prefix = "OpenVisionLab.LiveCaptureFolder.Protocol.1";
    internal const string CapabilityArgument = "--live-capture-capability-v1";
    internal const string LaunchArgument = "--live-capture-folder-v1";

    internal static bool ReportCapability(IReadOnlyList<string> args, TextWriter output)
    {
        if (args.Count == 0 || args[0] != CapabilityArgument) return false;
        if (args.Count != 2 || !IsNonce(args[1])) throw new ArgumentException("Invalid live capture capability request.");
        output.WriteLine($"{Prefix} CAPABLE {args[1]}");
        return true;
    }

    internal static LiveFolderLaunch? Read(IReadOnlyList<string> args)
    {
        if (!args.Any(a => a.Equals(LaunchArgument, StringComparison.OrdinalIgnoreCase) ||
            a.Equals(CapabilityArgument, StringComparison.OrdinalIgnoreCase))) return null;
        if (args.Count != 6 || args[0] != LaunchArgument || !IsNonce(args[4]) || args[5] is not ("en" or "ko")
            || !Path.IsPathFullyQualified(args[1]) || !Path.IsPathFullyQualified(args[3])
            || string.IsNullOrWhiteSpace(args[2]) || !args[1].EndsWith(".ovmachine", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A saved Machine Studio recipe, camera and output folder are required.");
        return new(Path.GetFullPath(args[1]), args[2], Path.GetFullPath(args[3]), args[4], args[5] == "ko");
    }

    private static bool IsNonce(string value) => Guid.TryParseExact(value, "N", out _);
}
