using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Dialogs;

namespace OpenVisionLab.MachineStudio.Modules.ImageSets;

internal partial class ImageSetImportDialog : Window
{
    public ImageSetImportDialog(ImageSetEditor editor, double scale)
    {
        DataContext = editor;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        WindowWorkArea.Track(this, onFit: () =>
            Card.MaxWidth = Math.Max(1, (MaxWidth - ScaleRoot.Margin.Left - ScaleRoot.Margin.Right) / scale));
        editor.ImportSucceeded += CloseAfterImport;
        Closed += (_, _) => editor.ImportSucceeded -= CloseAfterImport;
    }

    private void CloseAfterImport() => DialogResult = true;
}
