using System.Globalization;
using System.IO;
using Microsoft.Win32;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Recipes;
using OpenVisionLab.Wpf.MessageDialogs;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// Owns native project-file selection and the copy overwrite confirmation.
/// </summary>
internal sealed class ProjectFileDialogHost
{
    private readonly Func<FileDialog, Window?, bool?> _showDialog;

    private readonly Func<string, bool> _confirmRecipeCopyOverwrite;

    internal ProjectFileDialogHost(Func<FileDialog, Window?, bool?>? showDialog = null, Func<string, bool>? confirmRecipeCopyOverwrite = null)
    {
        _showDialog = showDialog ?? ((dialog, owner) => owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner));
        _confirmRecipeCopyOverwrite = confirmRecipeCopyOverwrite ?? ConfirmRecipeCopyOverwrite;
    }

    internal string? SelectProjectToOpen()
    {
        var dialog = new OpenFileDialog
        {
            Filter = OpenVisionLanguageService.T("RecipePackage.OpenFilter"),
            CheckFileExists = true,
            Multiselect = false
        };
        return Show(dialog);
    }

    internal string? SelectRestoredRun() => Show(new OpenFileDialog
    {
        Title = OpenVisionLanguageService.T("RunHistory.RestoredTitle"),
        Filter = "JSON (*.json)|*.json",
        CheckFileExists = true,
        Multiselect = false,
        RestoreDirectory = true
    });

    internal string? SelectRecoveryProjectToOpen() =>
        RecoveryFileOpenDialog.ShowDialog(ResolveOwner(Keyboard.FocusedElement as UIElement) ?? Application.Current?.MainWindow);

    internal string? SelectProjectSaveAs(string? projectName)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Machine projects (*.ovmachine)|*.ovmachine|All files (*.*)|*.*",
            FileName = string.IsNullOrWhiteSpace(projectName)
                ? "machine-project.ovmachine"
                : $"{projectName}.ovmachine"
        };
        return Show(dialog);
    }

    internal string? SelectPackageDirectory()
    {
        var dialog = new OpenFolderDialog { Title = OpenVisionLanguageService.T("RecipePackage.ImportFolder") };
        var owner = ResolveOwner(Keyboard.FocusedElement as UIElement);
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true ? dialog.FolderName : null;
    }

    internal ProjectCopyDestination? SelectRecipeCopyDestination(string fileName) => SelectDestination(fileName, export: false);

    internal ProjectCopyDestination? SelectRecipeExportDestination(string fileName) => SelectDestination(fileName, export: true);

    private ProjectCopyDestination? SelectDestination(string fileName, bool export)
    {
        var dialog = new SaveFileDialog
        {
            Filter = export ? OpenVisionLanguageService.T("RecipePackage.ExportFilter")
                : "Machine projects (*.ovmachine)|*.ovmachine|All files (*.*)|*.*",
            FileName = fileName,
            DefaultExt = ".ovmachine",
            AddExtension = true,
            OverwritePrompt = false
        };
        string Target(string path)
        {
            if (!export || dialog.FilterIndex != 2 || RecipePackage.IsPackage(path)) return path;
            return path.EndsWith(".ovmachine", StringComparison.OrdinalIgnoreCase)
                ? Path.ChangeExtension(path, RecipePackage.Extension) : path + RecipePackage.Extension;
        }
        ProjectCopyDestination? choice = null;
        IOException? selectionFailure = null;
        dialog.FileOk += (_, _) =>
        {
            choice = null;
            selectionFailure = null;
            try
            {
                string target = Target(dialog.FileName);
                choice = export && RecipePackage.IsPackage(target) ? ProjectCopyDestination.CreateNew(target)
                    : ProjectCopyDestination.ObserveSelection(target);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                selectionFailure = new IOException(exception.Message, exception);
            }
        };

        if (Show(dialog) is not { } selectedPath) return null;
        if (selectionFailure is not null) throw selectionFailure;
        if (choice is null || !string.Equals(choice.Path, Path.GetFullPath(Target(selectedPath)), StringComparison.OrdinalIgnoreCase))
            return null;
        if (export && RecipePackage.IsPackage(choice.Path))
        {
            var options = new WpfMessageDialogOptions
            {
                Title = OpenVisionLanguageService.T("RecipePackage.ExportTitle"),
                Message = OpenVisionLanguageService.T("RecipePackage.ExportConfirm"),
                Kind = WpfMessageDialogKind.Warning,
                DefaultResult = WpfMessageDialogResult.Cancel,
                PrimaryButtonText = OpenVisionLanguageService.T("RecipePackage.ExportAction"),
                TertiaryButtonText = OpenVisionLanguageService.T("MessageBox.Cancel")
            };
            return WpfMessageDialog.Show(ResolveOwner(Keyboard.FocusedElement as UIElement), options) == WpfMessageDialogResult.Yes
                ? choice : null;
        }
        if (!choice.ExistingFileObserved) return choice;
        return _confirmRecipeCopyOverwrite(choice.Path) ? choice.ApproveOverwrite() : null;
    }

    private static bool ConfirmRecipeCopyOverwrite(string path)
    {
        var options = new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.T("Gallery.CreateCopy"),
            Message = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Gallery.CopyOverwriteConfirm"), path),
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.Cancel,
            PrimaryButtonText = OpenVisionLanguageService.T("Gallery.CopyOverwrite"),
            TertiaryButtonText = OpenVisionLanguageService.T("MessageBox.Cancel")
        };
        return WpfMessageDialog.Show(ResolveOwner(Keyboard.FocusedElement as UIElement), options) == WpfMessageDialogResult.Yes;
    }

    private static Window? ResolveOwner(UIElement? focused) =>
        (focused is null ? null : Window.GetWindow(focused))
            ?? Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);

    private string? Show(FileDialog dialog)
    {
        var previousFocus = Keyboard.FocusedElement as UIElement;
        var owner = ResolveOwner(previousFocus);
        try
        {
            return _showDialog(dialog, owner) == true ? dialog.FileName : null;
        }
        finally
        {
            if (owner is { IsVisible: true })
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
                {
                    if (owner.IsVisible && owner.IsActive)
                    {
                        if (previousFocus is { IsVisible: true, IsEnabled: true }) previousFocus.Focus();
                        else owner.Focus();
                    }
                }));
        }
    }
}
