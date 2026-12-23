using OpenVisionLab.IO;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Machine Studio discovery order and the shared snapshot of the configured library.</summary>
public static class IndustrialSampleLibrary
{
    private const string Prefix = "field:";
    private const string RootVariable = "OPENVISIONLAB_MACHINE_STUDIO_SPECIMEN_ROOT";
    private static readonly string? DevelopmentLocator = typeof(IndustrialSampleLibrary).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>()
        .FirstOrDefault(entry => entry.Key == "OpenVisionLab.DevelopmentSpecimenLocator")?.Value;
    private const string Manifest = "inspection-hashes.tsv";
    private const string MissingPack = "The local specimen pack could not be read. Set " + RootVariable
        + " to the local specimen pack directory.";
    private static readonly object CatalogLock = new();
    private static SpecimenCatalog? _catalog;
    private static DateTime _manifestWriteTime;

    // The Studio host opts in. Other consumers keep the environment, bundle and legacy locator discovery order.
    private static string? PreferenceFile { get; set; }
    public static int PreferenceRevision { get; private set; }

    public static void ConfigurePreference(string settingsDirectory) =>
        PreferenceFile = Path.Combine(settingsDirectory, "specimen-folder.path");

    public static string Root => PreferredRoot is { } folder ? SpecimenCatalog.LocalPath(folder.Trim()) : DefaultRoot;

    public static string? PreferredRoot
    {
        get
        {
            if (PreferenceFile is not { } file || (!File.Exists(file) && !Directory.Exists(file))) return null;
            try { return File.ReadAllText(file); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
    }

    public static void SavePreference(string? selected)
    {
        string file = PreferenceFile ?? throw new InvalidOperationException("No specimen folder preference file was configured.");
        if (selected is null)
        {
            try { File.Delete(file); }
            catch (DirectoryNotFoundException) { }
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Write(file, path => File.WriteAllText(path, selected));
        }
        lock (CatalogLock)
        {
            _catalog = null;
            PreferenceRevision++;
        }
    }

    public static string DefaultRoot
    {
        get
        {
            string? configured = Environment.GetEnvironmentVariable(RootVariable);
            if (!string.IsNullOrWhiteSpace(configured)) return SpecimenCatalog.LocalPath(configured.Trim());

            string bundled = Path.Combine(AppContext.BaseDirectory, "Specimens");
            if (File.Exists(Path.Combine(bundled, Manifest))) return bundled;

            try
            {
                if (string.IsNullOrWhiteSpace(DevelopmentLocator)) throw new IOException(MissingPack);
                using var reader = File.OpenText(DevelopmentLocator);
                string? path = reader.ReadLine();
                if (path is null || reader.ReadLine() is not null) throw new InvalidDataException(MissingPack);
                return SpecimenCatalog.LocalPath(path.Trim());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new IOException(MissingPack);
            }
        }
    }

    public static IReadOnlyList<string> ReadKeys() => GetCatalog().Keys;

    public static string? ActiveSelection(VirtualCameraDefinition? camera) =>
        camera is { SingleImageSource: null, Generator: null, ImageSetId: null, PixelInspection: null } ? camera.IndustrialSample : null;

    public static bool Matches(SpecimenCatalog catalog, string selection, string? expected)
    {
        string fingerprint = catalog.FingerprintFor(selection);
        return expected is null || string.Equals(fingerprint, expected, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLibraryKey(string? key) => key?.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) == true;

    public static IndustrialSampleData Load(string key) => GetCatalog().Load(key);
    public static string TexturePath(string key) => GetCatalog().TexturePath(key);

    internal static SpecimenCatalog GetCatalog()
    {
        string root = Root;
        lock (CatalogLock)
        {
            var writeTime = File.GetLastWriteTimeUtc(Path.Combine(root, Manifest));
            if (_catalog is not null && _catalog.Root == root && _manifestWriteTime == writeTime) return _catalog;
            var catalog = new SpecimenCatalog(root);
            _manifestWriteTime = writeTime;
            return _catalog = catalog;
        }
    }
}
