using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Examples.MeanInspection;

internal sealed class InspectCommand(string moduleFolder) : IHeadlessCommand
{
    public IReadOnlyList<string> Switches { get; } = ["--inspect-mono8"];

    public async Task<int> RunAsync(IReadOnlyList<string> args)
    {
        if (args.Count != 6 || !args[0].Equals(Switches[0], StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(args[2], out var width) || width <= 0
            || !int.TryParse(args[3], out var height) || height <= 0
            || (long)width * height > 16 * 1024 * 1024
            || !byte.TryParse(args[4], out var threshold))
        {
            Console.Error.WriteLine("Usage: --inspect-mono8 <frame.raw> <width> <height> <threshold> <new-result.json>");
            return 2;
        }

        try
        {
            string output = Path.GetFullPath(args[5]);
            if (File.Exists(output)) throw new IOException("Choose a new output file.");
            byte[] pixels = new byte[width * height];
            using (var input = File.OpenRead(args[1]))
            {
                if (input.Length != pixels.Length) throw new InvalidDataException("Expected exactly width × height Mono8 bytes.");
                input.ReadExactly(pixels);
            }

            var camera = new DeterministicVirtualCamera(new VirtualCameraConfiguration(
                "demo", "Mono8", exposureTicks: 1, transferTicks: 1, PlaceholderInspectionDecision.Fail));
            // A fresh camera's first frame uses acquisition ordinal 1.
            var frame = new VirtualCameraFrameEvidence(
                $"{camera.Id}/frame/00000001", Path.GetFileName(args[1]), Digest(pixels), pixels.Length, width, height, "Mono8");
            string recipe = FormattableString.Invariant($"mean >= {threshold}");
            var shot = camera.Trigger(recipe, frame, waitForExternalResult: true);
            if (!shot.IsAccepted) throw new InvalidDataException($"Camera trigger rejected: {shot.ErrorCode}.");
            camera.Tick(); // Exposure
            camera.Tick(); // Transfer
            if (camera.State != VirtualCameraState.AwaitingExternalResult)
                throw new InvalidDataException("The camera did not request an inspection.");

            Guid transaction = Guid.NewGuid();
            Guid request = Guid.NewGuid();
            byte[] document = await InspectAsync(transaction, request, width, height, threshold, pixels);
            var reply = JsonSerializer.Deserialize<InspectionReply>(document);
            if (reply is null || reply.TransactionId != transaction || reply.RequestId != request
                || reply.AcknowledgementId == Guid.Empty || reply.ResultId == Guid.Empty
                || reply.InputSha256 != frame.ContentSha256 || reply.Width != width || reply.Height != height
                || reply.Threshold != threshold || reply.Mean is < 0 or > 255
                || reply.Decision != (reply.Mean >= threshold ? "OK" : "NG"))
                throw new InvalidDataException("The reply does not match this frame and inspection request.");

            var correlation = new ExternalInspectionCorrelationIdentity(
                "mean-example", "1.0", "inspect", "capture", camera.Id, shot.AcquisitionId!, frame.FrameId,
                "px", "TwoD", "Mono8", reply.InputSha256, Digest(Encoding.UTF8.GetBytes(recipe)),
                new ExternalInspectionConsumerIdentity("MeanInspector", "1.0.0", "unversioned", "example"));
            bool ok = reply.Decision == "OK";
            var admission = camera.ApplyExternalResult(new VirtualCameraExternalResultEvidence(
                transaction, request, reply.AcknowledgementId, reply.ResultId, Digest(document), correlation,
                ExternalInspectionResultStatus.Completed, ok ? ExternalInspectionOutcome.Pass : ExternalInspectionOutcome.Ng,
                transaction.ToString("N"), ok ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail));
            var snapshot = camera.CaptureSnapshot();
            if (!admission.IsAccepted || snapshot.State != VirtualCameraState.FrameReady || snapshot.Result is null)
                throw new InvalidDataException($"Camera rejected the inspection result: {admission.ErrorCode}.");

            var report = new
            {
                reply.TransactionId, reply.ResultId, reply.InputSha256, reply.Width, reply.Height, reply.Threshold, reply.Mean,
                Decision = snapshot.Result.Decision == PlaceholderInspectionDecision.Pass ? "OK" : "NG",
                State = snapshot.State.ToString()
            };
            string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(report));
                File.Move(temporary, output);
            }
            finally
            {
                File.Delete(temporary);
            }
            return 0;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidDataException or JsonException or Win32Exception or TimeoutException or InvalidOperationException)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    private async Task<byte[]> InspectAsync(Guid transaction, Guid request, int width, int height, byte threshold, byte[] pixels)
    {
        var start = new ProcessStartInfo(Path.Combine(moduleFolder, "MeanInspector.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            ArgumentList =
            {
                transaction.ToString(), request.ToString(), width.ToString(CultureInfo.InvariantCulture),
                height.ToString(CultureInfo.InvariantCulture), threshold.ToString(CultureInfo.InvariantCulture)
            }
        };
        using var worker = Process.Start(start) ?? throw new IOException("Could not start MeanInspector.");
        try
        {
            return await ExchangeAsync(worker, pixels).WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            if (!worker.HasExited)
            {
                worker.Kill(entireProcessTree: true);
                await worker.WaitForExitAsync();
            }
        }
    }

    private static async Task<byte[]> ExchangeAsync(Process worker, byte[] pixels)
    {
        await using (Stream input = worker.StandardInput.BaseStream)
            await input.WriteAsync(pixels);

        byte[] response = new byte[4097];
        int count = await worker.StandardOutput.BaseStream.ReadAtLeastAsync(response, response.Length, throwOnEndOfStream: false);
        if (count == response.Length) throw new InvalidDataException("Inspector reply exceeds 4096 bytes.");
        await worker.WaitForExitAsync();
        if (worker.ExitCode != 0) throw new InvalidDataException($"Inspector failed with exit code {worker.ExitCode}.");
        return response[..count];
    }

    private static string Digest(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
