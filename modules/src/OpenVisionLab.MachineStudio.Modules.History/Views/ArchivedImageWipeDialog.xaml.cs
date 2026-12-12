using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class ArchivedImageWipeDialog : Window
{
    internal ArchivedImageWipeDialog(ArchivedImageWipe pair, double scale)
    {
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        Frame.Width = pair.BaselineImage.PixelWidth;
        SplitLine.Height = Frame.Height = pair.BaselineImage.PixelHeight;
        BaselineImage.Source = pair.BaselineImage;
        SelectedImage.Source = pair.SelectedImage;
        BaselineEvidence.Text = Describe(pair.BaselineRun, pair.BaselineCamera, pair.BaselineRecord);
        SelectedEvidence.Text = Describe(pair.SelectedRun, pair.SelectedCamera, pair.SelectedRecord);
        // 촬영 ID · 보관 경로 · 내용 SHA-256은 화면 글에서 빼고 도움말에 둔다(지원 · 진단용).
        BaselineEvidence.ToolTip = Tip(pair.BaselineRecord);
        SelectedEvidence.ToolTip = Tip(pair.SelectedRecord);
        UpdateBoundary();
        Loaded += (_, _) => Keyboard.Focus(Boundary);
    }

    private static string Describe(string run, string camera, RunCaptureRecord frame) =>
        $"{run} · {camera} · {ScreenNames.Capture(frame.AcquisitionId)}\n{frame.Width} × {frame.Height} · {frame.PixelFormat} · {frame.MillimetersPerPixelX:G} × {frame.MillimetersPerPixelY:G} mm/px";

    private static string Tip(RunCaptureRecord frame) =>
        string.Join("\n", new[] { frame.AcquisitionId, frame.SourceRelativePath, frame.ContentSha256 }.Where(value => !string.IsNullOrEmpty(value)));

    private void OnBoundaryChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BoundaryValue is not null) UpdateBoundary();
    }

    private void UpdateBoundary()
    {
        var split = Math.Round(Frame.Width * Boundary.Value / 100, MidpointRounding.AwayFromZero);
        BaselineImage.Clip = new RectangleGeometry(new Rect(0, 0, split, Frame.Height));
        Canvas.SetLeft(SplitLine, split - SplitLine.Width / 2);
        SplitLine.Visibility = split > 0 && split < Frame.Width ? Visibility.Visible : Visibility.Collapsed;
        BoundaryValue.Text = string.Format(OpenVisionLanguageService.T("RunHistory.Wipe.BoundaryFormat"), Boundary.Value);
    }
}
