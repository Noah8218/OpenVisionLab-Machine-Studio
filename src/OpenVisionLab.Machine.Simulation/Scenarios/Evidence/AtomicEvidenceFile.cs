namespace OpenVisionLab.Machine.Simulation.Scenarios;

/// <summary>
/// Preserves the public Simulation API for writing evidence files.
/// </summary>
public static class AtomicEvidenceFile
{
    public static void Write(string fullPath, Action<string> writeTemporaryFile) =>
        OpenVisionLab.IO.AtomicFile.Write(fullPath, writeTemporaryFile);

    public static Task WriteAsync(
        string fullPath,
        Func<string, CancellationToken, Task> writeTemporaryFile,
        CancellationToken cancellationToken = default) =>
        OpenVisionLab.IO.AtomicFile.WriteAsync(fullPath, writeTemporaryFile, cancellationToken);
}
