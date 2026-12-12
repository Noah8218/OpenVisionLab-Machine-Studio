using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OpenVisionLab.Machine.Persistence.Projects;

/// <summary>The selected name and, for an approved replacement, the version observed before confirmation.</summary>
public sealed class ProjectCopyDestination
{
    private readonly FileVersion? _expected;
    private readonly bool _overwriteApproved;

    private ProjectCopyDestination(string path, FileVersion? expected, bool overwriteApproved = false)
    {
        Path = path;
        _expected = expected;
        _overwriteApproved = overwriteApproved;
    }

    public string Path { get; }
    public bool ExistingFileObserved => _expected is not null;

    public ProjectCopyDestination ApproveOverwrite() => ExistingFileObserved
        ? new(Path, _expected, overwriteApproved: true)
        : throw new InvalidOperationException("No existing copy destination was selected.");

    public static ProjectCopyDestination CreateNew(string path) => new(System.IO.Path.GetFullPath(path), null);

    /// <summary>Capture the file presented by the picker. The caller must confirm a replacement before using the result.</summary>
    public static ProjectCopyDestination ObserveSelection(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        using var file = OpenIfPresent(path);
        return new(path, file is null ? null : ReadVersion(file));
    }

    internal FileStream OpenExpectedDestination()
    {
        if (!_overwriteApproved) throw new IOException("Replacing the existing copy destination was not approved.");
        var file = OpenIfPresent(Path);
        try
        {
            if (file is not null && ReadVersion(file) == _expected)
                return file;
        }
        catch
        {
            file?.Dispose();
            throw;
        }

        file?.Dispose();
        throw new IOException($"The selected destination changed: {Path}");
    }

    public static bool TargetsProtectedPath(string path, string protectedFile, string protectedDirectory)
    {
        protectedFile = System.IO.Path.GetFullPath(protectedFile);
        protectedDirectory = System.IO.Path.GetFullPath(protectedDirectory);
        path = System.IO.Path.GetFullPath(path);
        if (IsProtectedName(path, protectedFile, protectedDirectory)) return true;
        using var target = OpenIfPresent(path);
        if (target is null) return false;
        using var source = OpenIfPresent(protectedFile);
        if (source is not null && ReadIdentity(target.SafeFileHandle) == ReadIdentity(source.SafeFileHandle)) return true;
        var resolvedDirectory = source is not null && IsProtectedName(protectedFile, string.Empty, protectedDirectory)
            ? System.IO.Path.GetDirectoryName(ReadFinalPath(source.SafeFileHandle))! : protectedDirectory;
        return IsProtectedName(ReadFinalPath(target.SafeFileHandle), protectedFile, resolvedDirectory);
    }

    private static bool IsProtectedName(string path, string protectedFile, string protectedDirectory) =>
        path.Equals(protectedFile, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(protectedDirectory) + System.IO.Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static FileStream? OpenIfPresent(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static FileVersion ReadVersion(FileStream file) =>
        new(ReadIdentity(file.SafeFileHandle), Convert.ToHexString(SHA256.HashData(file)));

    private static FileIdentity ReadIdentity(SafeFileHandle handle)
    {
        const int fileIdInfo = 18;
        if (!GetFileInformationByHandleEx(handle, fileIdInfo, out var id, (uint)Marshal.SizeOf<FileIdentity>())
            || (id.IdLow == 0 && id.IdHigh == 0))
            throw new IOException("The file system did not provide a stable file identity.");
        return id;
    }

    private static string ReadFinalPath(SafeFileHandle handle)
    {
        var path = new StringBuilder(512);
        uint length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 0);
        if (length >= path.Capacity)
        {
            path.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 0);
        }
        if (length == 0 || length >= path.Capacity)
            throw new IOException("The selected file's path could not be resolved.", new Win32Exception());
        string fullPath = path.ToString();
        if (fullPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + fullPath[8..];
        return fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullPath[4..] : fullPath;
    }

    private sealed record FileVersion(FileIdentity Id, string Sha256);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct FileIdentity(ulong VolumeSerialNumber, ulong IdLow, ulong IdHigh);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdentity info, uint infoSize);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint pathLength, uint flags);
}
