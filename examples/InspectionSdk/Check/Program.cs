using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.Machine.Extensibility;

var catalog = MachineModuleLoader.Load(Path.Combine(AppContext.BaseDirectory, MachineModuleLoader.FolderName));
foreach (var problem in catalog.Problems)
    Console.Error.WriteLine($"{problem.Id} {problem.ReasonKey} {problem.Detail}");

var command = catalog.Get<IHeadlessCommand>();
if (catalog.Loaded.Count != 1 || catalog.Loaded[0].Id != "example.mean-inspection"
    || catalog.Problems.Count != 0 || command is null || !command.Switches.Contains("--inspect-mono8"))
    throw new InvalidOperationException("Install the mean inspection example in the Check host's Modules directory.");

var output = Directory.CreateTempSubdirectory("MeanInspection-").FullName;
Console.WriteLine($"Check files: {output}");
string frame = Path.Combine(output, "demo frame.raw");
byte[] pixels = [0, 100, 100, 200];
File.WriteAllBytes(frame, pixels);

Task<int> Inspect(string width, string threshold, string target) =>
    command.RunAsync(["--inspect-mono8", frame, width, "2", threshold, target]);

async Task<Guid> Verify(byte threshold, string expected)
{
    string target = Path.Combine(output, expected + ".json");
    if (await Inspect("2", threshold.ToString(), target) != 0) throw new InvalidOperationException("Inspection failed.");
    using var report = JsonDocument.Parse(File.ReadAllBytes(target));
    var result = report.RootElement;
    if (result.GetProperty("State").GetString() != "FrameReady" || result.GetProperty("Decision").GetString() != expected
        || result.GetProperty("Threshold").GetByte() != threshold || result.GetProperty("Mean").GetDouble() != 100
        || result.GetProperty("InputSha256").GetString() != Convert.ToHexString(SHA256.HashData(pixels)))
        throw new InvalidDataException($"Unexpected camera result for threshold {threshold}.");
    return result.GetProperty("TransactionId").GetGuid();
}

Guid first = await Verify(100, "OK");
Console.WriteLine("Expect rejection of a truncated frame and an existing output.");
string invalid = Path.Combine(output, "invalid.json");
if (await Inspect("3", "100", invalid) != 1 || File.Exists(invalid)
    || await Inspect("2", "100", frame) != 1 || !File.ReadAllBytes(frame).SequenceEqual(pixels))
    throw new InvalidOperationException("Invalid input or output was accepted.");

Guid second = await Verify(101, "NG");
if (first == second || first == Guid.Empty || second == Guid.Empty)
    throw new InvalidOperationException("Inspection transaction IDs must be distinct.");
Console.WriteLine("PASS: module loaded, camera OK/NG, invalid frame rejected, input preserved.");
