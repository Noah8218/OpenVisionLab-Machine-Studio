using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;

namespace OpenVisionLab.Machine.Simulation.History;

/// <summary>One explicitly selected saved project, camera and local output folder.</summary>
public sealed record LiveCaptureIdentity(
    Guid SessionId, string ProjectId, string ProjectPath, long RuntimeGeneration, string RunId,
    string CameraId, string AcquisitionId, string FrameId, long Tick, string Sha256);

public sealed record LiveCaptureEvent(string State, LiveCaptureIdentity? Capture, long Epoch,
    long Timestamp, string? Detail);

public sealed record LiveCaptureStatus(int Accepted, int Written, int AlreadyPresent,
    int Overflow, int Invalidated, int Failed, int OutsideScope, int Unsupported, int Duplicate,
    int Outstanding, long RetainedBytes, int PeakOutstanding, long PeakBytes, bool Closed,
    IReadOnlyList<LiveCaptureEvent> Recent);

public sealed class LiveCaptureTicket
{
    internal LiveCaptureTicket(LiveCaptureIdentity identity, RunCaptureSnapshot capture, long epoch) =>
        (Identity, Capture, Epoch) = (identity, capture, epoch);
    public LiveCaptureIdentity Identity { get; }
    public RunCaptureSnapshot Capture { get; }
    public long Epoch { get; }
    internal bool Publishing { get; set; }
}

/// <summary>
/// A per-recorder, bounded handoff. The gate protects only small memory state.
/// The simulation worker never waits for the reader or for file I/O.
/// </summary>
public sealed class LiveCaptureMailbox
{
    private const int EventCapacity = 64;
    private readonly object _gate = new();
    private readonly Channel<LiveCaptureTicket> _queue;
    private readonly HashSet<LiveCaptureIdentity> _inFlight = [];
    private readonly LiveCaptureEvent?[] _events = new LiveCaptureEvent?[EventCapacity];
    private readonly int _maxOutstanding;
    private readonly long _maxBytes;
    private int _eventCursor, _eventCount;
    private object? _owner;
    private long _epoch = 1;
    private bool _closed;
    private int _accepted, _written, _already, _overflow, _invalidated, _failed;
    private int _outsideScope, _unsupported, _duplicate, _peakOutstanding;
    private long _bytes, _peakBytes;

    public LiveCaptureMailbox(string projectId, string savedProjectPath, string cameraId,
        string destination, int maxOutstanding = 16, long maxBytes = 32L * 1024 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cameraId);
        ArgumentException.ThrowIfNullOrWhiteSpace(savedProjectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (maxOutstanding <= 0 || maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxOutstanding));
        ProjectId = projectId;
        ProjectPath = Path.GetFullPath(savedProjectPath);
        CameraId = cameraId;
        Destination = Path.GetFullPath(destination);
        _maxOutstanding = maxOutstanding;
        _maxBytes = maxBytes;
        _queue = Channel.CreateBounded<LiveCaptureTicket>(new BoundedChannelOptions(maxOutstanding)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });
    }

    public Guid SessionId { get; } = Guid.NewGuid();
    public string ProjectId { get; }
    public string ProjectPath { get; }
    public string CameraId { get; }
    public string Destination { get; }
    public ChannelReader<LiveCaptureTicket> Reader => _queue.Reader;

    internal bool TryBind(object owner)
    {
        lock (_gate)
        {
            if (_closed || _owner is not null && !ReferenceEquals(_owner, owner)) return false;
            _owner = owner;
            return true;
        }
    }

    internal void TryOffer(object owner, string projectId, string? projectPath,
        long generation, string runId, RunCaptureSnapshot frame)
    {
        var capture = frame.Metadata;
        lock (_gate)
        {
            if (_closed || !ReferenceEquals(_owner, owner)) return;
            // The recorder receives the saved project path from the existing project owner.
            // Normalize separators here without resolving or opening any filesystem path.
            if (projectId != ProjectId || projectPath is null ||
                !string.Equals(projectPath.Replace('/', '\\'), ProjectPath, StringComparison.OrdinalIgnoreCase) ||
                capture.CameraId != CameraId)
            {
                _outsideScope++;
                return;
            }
            if (capture.PixelFormat != "Gray8" || frame.Pixels.IsDefaultOrEmpty ||
                capture.ContentSha256 is not { Length: 64 } sha || capture.FrameId is not { } frameId ||
                string.IsNullOrEmpty(capture.AcquisitionId) || capture.RuntimeGeneration != generation)
            {
                _unsupported++;
                return;
            }
            var identity = new LiveCaptureIdentity(SessionId, projectId, ProjectPath, generation, runId,
                capture.CameraId, capture.AcquisitionId, frameId, capture.Tick, sha);
            if (_inFlight.Contains(identity))
            {
                _duplicate++;
                Record("Duplicate", identity, _epoch, null);
                return;
            }
            var ticket = new LiveCaptureTicket(identity, frame, _epoch);
            if (_inFlight.Count >= _maxOutstanding || frame.Pixels.Length > _maxBytes - _bytes || !_queue.Writer.TryWrite(ticket))
            {
                _overflow++;
                Record("Overflow", identity, _epoch, "The selected capture did not fit the bounded export queue.");
                return;
            }
            _inFlight.Add(identity);
            _bytes += frame.Pixels.Length;
            _peakOutstanding = Math.Max(_peakOutstanding, _inFlight.Count);
            _peakBytes = Math.Max(_peakBytes, _bytes);
            _accepted++;
            Record("Accepted", identity, _epoch, null);
        }
    }

    public bool IsCurrent(LiveCaptureTicket ticket)
    {
        lock (_gate) return !_closed && _epoch == ticket.Epoch && _inFlight.Contains(ticket.Identity);
    }

    /// <summary>The one precommit decision. File work follows on the writer and outside the gate.</summary>
    public bool TryBeginPublishing(LiveCaptureTicket ticket)
    {
        lock (_gate)
        {
            if (_closed || _epoch != ticket.Epoch || ticket.Publishing || !_inFlight.Contains(ticket.Identity))
                return false;
            ticket.Publishing = true;
            Record("Publishing", ticket.Identity, ticket.Epoch, null);
            return true;
        }
    }

    public void Complete(LiveCaptureTicket ticket, LiveCaptureCompletion result, string? detail = null)
    {
        lock (_gate)
        {
            if (!_inFlight.Remove(ticket.Identity)) return;
            _bytes -= ticket.Capture.Pixels.Length;
            switch (result)
            {
                case LiveCaptureCompletion.Written: _written++; break;
                case LiveCaptureCompletion.AlreadyPresent: _already++; break;
                case LiveCaptureCompletion.Invalidated: _invalidated++; break;
                default: _failed++; break;
            }
            if (ticket.Publishing && _epoch != ticket.Epoch)
                detail = detail is null ? "Completed a commit authorized before invalidation." : detail + " Commit was authorized before invalidation.";
            Record(result.ToString(), ticket.Identity, ticket.Epoch, detail);
        }
    }

    internal void Invalidate(string reason)
    {
        lock (_gate)
        {
            if (_closed) return;
            _epoch++;
            Record("EpochChanged", null, _epoch, reason);
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            _owner = null;
            _epoch++;
            _queue.Writer.TryComplete();
            Record("Closed", null, _epoch, null);
        }
    }

    public LiveCaptureStatus GetStatus()
    {
        lock (_gate)
        {
            var recent = new LiveCaptureEvent[_eventCount];
            var start = (_eventCursor - _eventCount + EventCapacity) % EventCapacity;
            for (var i = 0; i < recent.Length; i++) recent[i] = _events[(start + i) % EventCapacity]!;
            return new(_accepted, _written, _already, _overflow, _invalidated, _failed,
                _outsideScope, _unsupported, _duplicate, _inFlight.Count, _bytes,
                _peakOutstanding, _peakBytes, _closed, recent);
        }
    }

    private void Record(string state, LiveCaptureIdentity? identity, long epoch, string? detail)
    {
        _events[_eventCursor] = new(state, identity, epoch, Stopwatch.GetTimestamp(), detail);
        _eventCursor = (_eventCursor + 1) % EventCapacity;
        _eventCount = Math.Min(_eventCount + 1, EventCapacity);
    }
}

public enum LiveCaptureCompletion
{
    Written, AlreadyPresent, Invalidated, Failed
}
