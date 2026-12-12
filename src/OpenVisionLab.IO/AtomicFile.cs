namespace OpenVisionLab.IO;

/// <summary>
/// Writes through a temporary file beside the destination, then replaces the destination.
/// Callers prepare the destination path and own serialization and encoding.
/// </summary>
public static class AtomicFile
{
    public static void Write(string fullPath, Action<string> writeTemporaryFile)
    {
        var temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            // The synchronous writer must finish and close its file before replacement.
            writeTemporaryFile(temporaryPath);
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public static async Task WriteAsync(
        string fullPath,
        Func<string, CancellationToken, Task> writeTemporaryFile,
        CancellationToken cancellationToken = default)
    {
        var temporaryPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await writeTemporaryFile(temporaryPath, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
