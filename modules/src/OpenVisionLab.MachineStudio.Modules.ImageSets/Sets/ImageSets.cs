using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.Modules.ImageSets;

internal sealed class ImageSets : IStudioImageSets
{
    private readonly IStudioImageSetsContext _context;
    private readonly ImageSetEditor _editor;
    private ImageSetImportDialog? _dialog;

    public ImageSets(IStudioImageSetsContext context)
    {
        _context = context;
        _editor = new ImageSetEditor(context, OpenImportDialog, SelectFolder, SelectFiles);
    }

    public event PropertyChangedEventHandler? PropertyChanged
    {
        add => _editor.PropertyChanged += value;
        remove => _editor.PropertyChanged -= value;
    }

    public object Editor => _editor;
    public object GenerationInput => this;
    public ICommand OpenImportDialogCommand => _editor.OpenImportDialogCommand;
    public ICommand BrowseCaptureCommand => _context.Frames.SelectFrame;
    public string RunInputSourceName => _editor.RunInputSourceName;

    public void Load(MachineProjectDocument project, string? projectPath, string? cameraId) => _editor.Load(project, projectPath, cameraId);
    public void SetProjectPath(string? projectPath) => _editor.SetProjectPath(projectPath);
    public void SelectCamera(string? cameraId) => _editor.SelectCamera(cameraId);
    public void RefreshSourceState() => _editor.RefreshSourceState();
    public bool UseLatestSet() => _editor.UseLatestSet();

    public FrameworkElement CreateView(StudioImageSetView view) => view switch
    {
        StudioImageSetView.Source or StudioImageSetView.Experiment => new ImageSetSourceView { DataContext = _editor },
        _ => new FrameworkElement { Visibility = Visibility.Collapsed }
    };

    public void Dispose()
    {
        _editor.Dispose();
        _dialog?.Close();
    }

    private void OpenImportDialog()
    {
        if (_dialog is not null || _context.Shell is not { } shell) return;
        _dialog = new ImageSetImportDialog(_editor, shell.Scale)
        {
            Owner = shell.Owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        try
        {
            _dialog.ShowDialog();
        }
        finally
        {
            _editor.CancelImport();
            _dialog = null;
        }
    }

    private string? SelectFolder(string root)
    {
        var picker = new OpenFolderDialog
        {
            InitialDirectory = root,
            Title = OpenVisionLanguageService.T("Camera.ImageSet.SelectFolder")
        };
        return picker.ShowDialog(_dialog) == true ? picker.FolderName : null;
    }

    private string[] SelectFiles(string root)
    {
        var picker = new OpenFileDialog
        {
            InitialDirectory = root,
            Title = OpenVisionLanguageService.T("Camera.ImageSet.SelectFiles"),
            Filter = OpenVisionLanguageService.T("ImageSets.Local.FileFilter"),
            Multiselect = true,
            CheckFileExists = true
        };
        return picker.ShowDialog(_dialog) == true ? picker.FileNames : [];
    }

    // Shared shell bindings for optional inputs remain inactive for local image sets.
    public ICommand OpenCreateDialogCommand => _editor.OpenCreateDialogCommand;
    public ICommand CancelCommand => OpenCreateDialogCommand;
    public bool HasApprovedHeightSet => false;
    public string VariationSubtitleText => string.Empty;
    public int? FixedRunNumber => null;
    public bool IsChoosingInput => false;
    public bool IsChoosing => false;
    public bool IsReadingInput => false;
    public object? LocalDisplay => null;
    public string LocalDisplayLabel => string.Empty;
    public bool UsePerCaptureGeneration() => false;
    public bool SelectAppliedApprovedHeightSet() => false;
    public bool CanUseFrameAsRunInput(string? cameraId) => false;
    public Task<bool> UseFrameAsRunInputAsync(byte[]? pgm, Func<bool>? isSelectionCurrent) => Task.FromResult(false);
    public bool? CancelInput() => null;
    public StudioFrameAssignment ReadDisplayedFrame(bool isDifference) => new(null, null, false, () => { });
    public void RefreshFrames() { }
    public void RestorePreviousSource() { }
}
