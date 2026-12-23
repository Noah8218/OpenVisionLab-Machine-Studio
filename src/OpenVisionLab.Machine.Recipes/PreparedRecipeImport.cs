using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.Machine.Recipes;

/// <summary>Dependencies outside the archive, derived from the document that was actually packaged.</summary>
public readonly record struct RecipeTransferRequirements(bool ExternalInspection, bool IndustrialSamples, bool Generator)
{
    public static RecipeTransferRequirements From(MachineProjectDocument recipe) => new(
        AcquisitionRuntime.RequiresExternalInspection(recipe),
        recipe.Devices.Any(device => IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null),
        recipe.Devices.Any(device => device.Camera?.Generator is not null));
}

/// <summary>Owns a verified copy until the caller accepts the switch from the current project.</summary>
public sealed class PreparedRecipeImport : IDisposable
{
    private readonly string _destination;
    private readonly ProjectAssetPathResolver _stage;
    private readonly List<string> _files = [];
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private bool _closed;

    internal PreparedRecipeImport(string parent, string packageName)
    {
        string name = packageName.TrimEnd(' ', '.');
        _destination = Path.Combine(parent, name.Length == 0 ? "recipe" : name);
        string stage = Path.Combine(parent, Path.GetRandomFileName());
        if (Path.Exists(stage)) throw new IOException("The temporary import folder already exists.");
        _stage = new ProjectAssetPathResolver(Directory.CreateDirectory(stage).FullName);
    }

    public RecipeTransferRequirements Requirements { get; internal set; }

    internal string DocumentPath => Path.Combine(_stage.ProjectRoot, RecipePackage.DocumentName);

    internal FileStream CreateFile(string name)
    {
        var asset = _stage.ResolveFileForWrite(name);
        if (asset.RelativePath != name) throw new InvalidDataException("The asset name is not canonical.");
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(asset.FullPath)!);
        for (var current = directory; current is not null && current.FullName != _stage.ProjectRoot; current = current.Parent)
            _folders.Add(current.FullName);
        var output = new FileStream(asset.FullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        _files.Add(name);
        return output;
    }

    /// <summary>Moves the complete folder into place without replacing another import, and returns its .ovmachine path.</summary>
    public string Publish()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        string folder = _destination;
        for (int copy = 2; Path.Exists(folder); copy++) folder = $"{_destination} ({copy})";
        Directory.Move(_stage.ProjectRoot, folder);
        _closed = true;
        return Path.Combine(folder, RecipePackage.DocumentName);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            if ((File.GetAttributes(_stage.ProjectRoot) & FileAttributes.ReparsePoint) != 0) return;
            foreach (var name in _files) File.Delete(_stage.ResolveFileForWrite(name).FullPath);
            foreach (var directory in _folders.OrderByDescending(path => path.Length)) Directory.Delete(directory);
            Directory.Delete(_stage.ProjectRoot);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Keep unrecognized files and preserve the original import error.
        }
    }
}
