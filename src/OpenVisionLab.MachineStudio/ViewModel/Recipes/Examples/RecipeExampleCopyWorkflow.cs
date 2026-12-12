using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Recipes;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Supplies the installed example folders and the shell's localized overwrite warning.</summary>
internal sealed class RecipeExampleCopyWorkflow
{
    private readonly RecipeCopyService _copies;
    private readonly Func<string> _getOverwriteRejectedMessage;

    internal RecipeExampleCopyWorkflow(ProjectDocumentFileStore projectStore, Func<string> getOverwriteRejectedMessage)
    {
        ArgumentNullException.ThrowIfNull(projectStore);
        _copies = new RecipeCopyService(projectStore);
        _getOverwriteRejectedMessage = getOverwriteRejectedMessage
            ?? throw new ArgumentNullException(nameof(getOverwriteRejectedMessage));
    }

    internal Task<string> CopyAsync(string sourcePath, string destinationPath) =>
        CopyAsync(sourcePath, ProjectCopyDestination.CreateNew(destinationPath));

    internal async Task<string> CopyAsync(string sourcePath, ProjectCopyDestination destination)
    {
        try
        {
            return await _copies.CopyExampleAsync(sourcePath, destination, RecipeExampleFolders.All);
        }
        catch (RecipeCopyException error) when (error.Error == RecipeCopyError.ProtectedExample)
        {
            throw new InvalidOperationException(_getOverwriteRejectedMessage(), error);
        }
    }
}
