using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

public partial class SemiconductorRecipeGalleryView : UserControl
{
    internal SemiconductorRecipeGalleryView(SemiconductorRecipeGalleryViewModel viewModel, FrameworkElement? guidePanel)
    {
        InitializeComponent();
        DataContext = viewModel;
        GuidePanelHost.Content = guidePanel;
    }
}
