using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

internal partial class BeltPlacementDialog : Window
{
    internal BeltPlacementDialog(BeltPlacementViewModel review, double scale)
    {
        InitializeComponent();
        DataContext = review;
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        ContentRendered += (_, _) =>
        {
            // Keep the scene visible to the right of the palette.
            if (Owner is { } owner && owner.ActualWidth > ActualWidth + 320 &&
                PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
            {
                var origin = target.TransformFromDevice.Transform(owner.PointToScreen(new Point(12, 0)));
                if (origin.X < Left && origin.X >= SystemParameters.VirtualScreenLeft)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = origin.X;
                }
            }
            Conveyors.Focus();
        };
    }

    private void ResetDetails(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => Details?.ScrollToTop();

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
