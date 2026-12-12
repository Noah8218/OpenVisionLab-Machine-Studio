using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using OpenVisionLab.Machine.Simulation.History;

namespace OpenVisionLab.MachineStudio.Model;

/// <summary>One off-engine consumer for an explicit saved-project selection.</summary>
internal sealed class LiveFolderCaptureWriter
{
    private readonly LiveCaptureMailbox _mailbox;
    private readonly Task _worker;

    internal LiveFolderCaptureWriter(LiveCaptureMailbox mailbox)
    {
        var directory = new DirectoryInfo(mailbox.Destination);
        if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Select an existing output folder without redirection.");
        _mailbox = mailbox;
        _worker = Task.Run(ConsumeAsync);
    }

    internal async Task<LiveFolderCloseResult> CloseAsync(TimeSpan maximumWait)
    {
        _mailbox.Close();
        var completed = await Task.WhenAny(_worker, Task.Delay(maximumWait)).ConfigureAwait(false) == _worker;
        if (completed) await _worker.ConfigureAwait(false);
        return new(completed, _mailbox.GetStatus());
    }

    private async Task ConsumeAsync()
    {
        while (await _mailbox.Reader.WaitToReadAsync().ConfigureAwait(false))
            DrainAvailable();
    }

    private void DrainAvailable()
    {
        // A synchronous leaf keeps no last ticket in the async state machine while it is idle.
        while (_mailbox.Reader.TryRead(out var ticket))
            Write(ticket);
    }

    internal static string GetOutputName(LiveCaptureIdentity identity)
    {
        if (!Guid.TryParseExact(identity.RunId, "N", out var id))
            throw new InvalidDataException("The capture does not belong to an identified run.");
        var cameraKey = Encoding.UTF8.GetBytes(identity.CameraId + "\0" + identity.AcquisitionId);
        var suffix = Convert.ToHexString(SHA256.HashData(cameraKey));
        return string.Create(CultureInfo.InvariantCulture, $"live-{id:N}-g{identity.RuntimeGeneration}-{suffix}.pgm");
    }

    private void Write(LiveCaptureTicket ticket)
    {
        var result = LiveCaptureCompletion.Failed;
        string? temporary = null;
        string? detail = null;
        try
        {
            if (!_mailbox.IsCurrent(ticket))
            {
                result = LiveCaptureCompletion.Invalidated;
                return;
            }

            var source = ticket.Capture.Pixels.AsSpan();
            var capture = ticket.Capture.Metadata;
            if (capture.Width is not > 0 || capture.Height is not > 0 || capture.ContentLength != source.Length ||
                !string.Equals(ticket.Identity.Sha256, Convert.ToHexString(SHA256.HashData(source)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The detached original does not match the recorded Gray8 evidence.");
            var dataLength = checked(capture.Width.Value * capture.Height.Value);
            var header = Array.Empty<byte>();
            if (source.Length == dataLength &&
                capture.SourceRelativePath?.EndsWith(".pgm", StringComparison.OrdinalIgnoreCase) != true)
                header = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
                    $"P5\n{capture.Width.Value} {capture.Height.Value}\n255\n"));
            else if (!IsRecordedP5(source, capture.Width.Value, capture.Height.Value, dataLength))
                throw new InvalidDataException("The recorded encoded input is not compatible Gray8 P5.");

            var target = Path.Combine(_mailbox.Destination, GetOutputName(ticket.Identity));
            var candidate = Path.Combine(_mailbox.Destination, "." + Guid.NewGuid().ToString("N") + ".tmp");
            using (var file = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = candidate;
                file.Write(header);
                file.Write(source);
                file.Flush(flushToDisk: true);
            }
            if (!_mailbox.TryBeginPublishing(ticket))
            {
                result = LiveCaptureCompletion.Invalidated;
                return;
            }

            try
            {
                File.Move(temporary, target, overwrite: false);
                temporary = null;
                result = LiveCaptureCompletion.Written;
            }
            catch (IOException) when (File.Exists(target))
            {
                if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0 ||
                    !SameFile(target, header, source))
                    throw new IOException("A different file already has the capture name.");
                result = LiveCaptureCompletion.AlreadyPresent;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            detail = e.Message;
            result = LiveCaptureCompletion.Failed;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    result = LiveCaptureCompletion.Failed;
                    detail = (detail is null ? "" : detail + " ") + "Could not remove the unpublished temporary file: " + e.Message;
                }
            }
            _mailbox.Complete(ticket, result, detail);
        }
    }

    private static bool SameFile(string target, ReadOnlySpan<byte> header, ReadOnlySpan<byte> source)
    {
        using var stream = File.OpenRead(target);
        if (stream.Length != (long)header.Length + source.Length) return false;
        Span<byte> scratch = stackalloc byte[4096];
        return Match(stream, header, scratch) && Match(stream, source, scratch);
    }

    private static bool Match(Stream stream, ReadOnlySpan<byte> expected, Span<byte> scratch)
    {
        while (!expected.IsEmpty)
        {
            var count = Math.Min(expected.Length, scratch.Length);
            stream.ReadExactly(scratch[..count]);
            if (!scratch[..count].SequenceEqual(expected[..count])) return false;
            expected = expected[count..];
        }
        return true;
    }

    private static bool IsRecordedP5(ReadOnlySpan<byte> bytes, int width, int height, int rasterLength)
    {
        int at = 0;
        if (!Token(bytes, ref at).SequenceEqual("P5"u8) ||
            !int.TryParse(Encoding.ASCII.GetString(Token(bytes, ref at)), NumberStyles.None, CultureInfo.InvariantCulture, out var fileWidth) ||
            !int.TryParse(Encoding.ASCII.GetString(Token(bytes, ref at)), NumberStyles.None, CultureInfo.InvariantCulture, out var fileHeight) ||
            !Token(bytes, ref at).SequenceEqual("255"u8) || fileWidth != width || fileHeight != height ||
            at == bytes.Length || !IsSpace(bytes[at])) return false;

        // Preserve an actual first raster byte even if it has a whitespace value.
        var delimiter = bytes[at++];
        if (delimiter == 13 && at < bytes.Length && bytes[at] == 10 && bytes.Length - at == rasterLength + 1) at++;
        return bytes.Length - at == rasterLength;
    }

    private static ReadOnlySpan<byte> Token(ReadOnlySpan<byte> bytes, ref int at)
    {
        while (at < bytes.Length)
        {
            if (IsSpace(bytes[at])) { at++; continue; }
            if (bytes[at] != (byte)'#') break;
            while (at < bytes.Length && bytes[at] is not (10 or 13)) at++;
        }
        var start = at;
        while (at < bytes.Length && !IsSpace(bytes[at]) && bytes[at] != (byte)'#') at++;
        return bytes[start..at];
    }

    private static bool IsSpace(byte value) => value == 32 || value is >= 9 and <= 13;
}

internal sealed record LiveFolderCloseResult(bool WriterFinished, LiveCaptureStatus Status);
