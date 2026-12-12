using System.Diagnostics;
using System.IO;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;

namespace OpenVisionLab.MachineStudio.Model;

/// <summary>Owns one explicitly launched capture subscription and its operator status stream.</summary>
internal sealed class LiveFolderSession
{
    private readonly object _gate = new();
    private readonly LiveFolderLaunch _selection;
    private readonly LiveCaptureMailbox _mailbox;
    private readonly LiveFolderCaptureWriter _writer;
    private readonly Func<LiveCaptureMailbox?, bool> _attach;
    private readonly Action<string> _report;
    private readonly bool _korean;
    private readonly CancellationTokenSource _statusCancellation = new();
    private readonly Task _reporter;
    private Task? _close;

    internal static LiveFolderSession Start(LiveFolderLaunch selection, string projectId,
        SimulationRuntimeConfiguration configuration, Func<LiveCaptureMailbox?, bool> attach, Action<string> report,
        int maxOutstanding = 16, long maxBytes = 32L * 1024 * 1024)
    {
        if (configuration.RunRecording is not { ProjectPath: { } actualPath } recording ||
            recording.RecipeId != projectId ||
            !string.Equals(Path.GetFullPath(actualPath), selection.ProjectPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The live capture selection does not match the saved project.");
        var camera = configuration.Cameras.FirstOrDefault(c => c.Id == selection.CameraId);
        if (camera is null || camera.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D
            || camera.ImageSet?.Items.Any(item => item.Source.PixelFormat == "HeightMapFloat32LE") == true)
            throw new InvalidOperationException("The selected saved project must contain the chosen 2D camera.");
        return new(selection, projectId, attach, report, maxOutstanding, maxBytes);
    }

    private LiveFolderSession(LiveFolderLaunch selection, string projectId,
        Func<LiveCaptureMailbox?, bool> attach, Action<string> report, int maxOutstanding, long maxBytes)
    {
        _selection = selection;
        _attach = attach;
        _report = report;
        _korean = selection.Korean;
        _mailbox = new(projectId, selection.ProjectPath, selection.CameraId, selection.Destination, maxOutstanding, maxBytes);
        _writer = new(_mailbox);
        if (!attach(_mailbox))
        {
            _mailbox.Close();
            throw new InvalidOperationException("The live capture selection could not be attached.");
        }
        _reporter = Task.Run(ReportChangesAsync);
    }

    internal void Ready() => Send($"{LiveFolderLaunch.Prefix} READY {_selection.Nonce}");

    internal void Reject(string reason)
    {
        Send($"{LiveFolderLaunch.Prefix} REJECTED {_selection.Nonce} {reason}");
        _ = CloseAsync(TimeSpan.FromMilliseconds(250));
    }

    internal Task CloseAsync(TimeSpan maximumWait)
    {
        lock (_gate)
        {
            if (_close is not null) return _close;
            // Detach is memory-only. The async task reports the final writer state without blocking Engine.
            _attach(null);
            _statusCancellation.Cancel();
            _close = Task.Run(() => FinishAsync(maximumWait));
            return _close;
        }
    }

    private async Task FinishAsync(TimeSpan maximumWait)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            var reportAllowance = TimeSpan.FromMilliseconds(Math.Min(50, maximumWait.TotalMilliseconds / 2));
            var result = await _writer.CloseAsync(maximumWait - reportAllowance).ConfigureAwait(false);
            var finalReport = Task.Run(() => Report(result.Status, result.WriterFinished ? "CLOSED" : "CLOSING"));
            var remaining = maximumWait - clock.Elapsed;
            if (remaining > TimeSpan.Zero)
                await Task.WhenAny(finalReport, Task.Delay(remaining)).ConfigureAwait(false);
        }
        finally
        {
            // The status output pipe may be slow. Its completion does not gate session shutdown.
            _ = _reporter.ContinueWith(_ => _statusCancellation.Dispose(), TaskScheduler.Default);
        }
    }

    private async Task ReportChangesAsync()
    {
        (int Accepted, int Written, int Existing, int Overflow, int Invalidated, int Failed, int Outside,
            int Unsupported, int Outstanding)? prior = null;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
            while (await timer.WaitForNextTickAsync(_statusCancellation.Token).ConfigureAwait(false))
            {
                var s = _mailbox.GetStatus();
                var values = (s.Accepted, s.Written, s.AlreadyPresent, s.Overflow,
                    s.Invalidated, s.Failed, s.OutsideScope, s.Unsupported, s.Outstanding);
                if (values == prior) continue;
                prior = values;
                Report(s, "STATUS");
            }
        }
        catch (OperationCanceledException) when (_statusCancellation.IsCancellationRequested) { }
    }

    private void Report(LiveCaptureStatus s, string phase)
    {
        var status = _korean
            ? $"저장 {s.Written} · 기존 {s.AlreadyPresent} · 큐 포화 {s.Overflow} · 쓰기 실패 {s.Failed} · 취소 {s.Invalidated} · 대기 {s.Outstanding} · 범위 밖 {s.OutsideScope} · 미지원 {s.Unsupported}"
            : $"Written {s.Written} · Existing {s.AlreadyPresent} · Overflow {s.Overflow} · Failed {s.Failed} · Invalidated {s.Invalidated} · Outstanding {s.Outstanding} · Outside scope {s.OutsideScope} · Unsupported {s.Unsupported}";
        var detail = s.Recent.LastOrDefault(e => e.State is "Overflow" or "Failed");
        if (detail?.Capture is { } identity)
            status += $" | {detail.State} {identity.CameraId}/{identity.AcquisitionId}, run {identity.RunId}, tick {identity.Tick}: {detail.Detail}";
        Send($"{LiveFolderLaunch.Prefix} {phase} {_selection.Nonce} {status}");
    }

    private void Send(string line)
    {
        try { _report(line); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
}
