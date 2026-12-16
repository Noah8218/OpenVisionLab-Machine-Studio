using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>Arranges the recipe start screen and scales it with the shell.</summary>
public partial class RecipeStartView : UserControl
{
    public RecipeStartView()
    {
        InitializeComponent();
        // x:Name을 TitleBar에 직접 달면 생성 코드가 OpenVisionLab.Wpf 아래에서 Wpf.Ui를 찾다 실패하므로 이름만 따로 등록한다.
        RegisterName("StartWindowCaption", StartCaptionLayer.Child);
        SizeChanged += (_, _) => ApplyMetrics();
        Loaded += (_, _) => ApplyMetrics();
    }

    private void OnPreviewGalleryLoaded(object sender, RoutedEventArgs e) => UpdateGalleryPreviews((StackPanel)sender);

    private void OnPreviewGalleryChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is StackPanel { IsLoaded: true } strip) UpdateGalleryPreviews(strip);
    }

    private static void UpdateGalleryPreviews(StackPanel strip)
    {
        var frames = strip.Children.OfType<Border>().ToArray();
        var pictures = (strip.DataContext as IStudioRecipeGallery)?.CreatePreviews(frames.Length);
        for (int index = 0; index < frames.Length; index++)
        {
            frames[index].Child = pictures is not null && index < pictures.Count
                ? new Viewbox { Stretch = Stretch.Uniform, Margin = new Thickness(2), Child = pictures[index] }
                : null;
            frames[index].Visibility = frames[index].Child is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    // 창 루트에서 이 화면까지 조상이 건 가로 배율. 창 밖에 붙지 않았거나 변환을 못 구하면 1.
    private double InheritedScale()
    {
        if (PresentationSource.FromVisual(this)?.RootVisual is not Visual root || ReferenceEquals(root, this)) return 1;
        try
        {
            var transform = TransformToAncestor(root);
            double scale = transform.Transform(new Point(1, 0)).X - transform.Transform(new Point(0, 0)).X;
            return scale > 0 ? scale : 1;
        }
        catch (InvalidOperationException) { return 1; }
    }

    /// <summary>시안 미디어 조건(배율 전 창 크기 기준)을 적용한다. 폭 규칙 다음에 높이 규칙이 덮는다.</summary>
    private void ApplyMetrics()
    {
        // 셸 안에서는 ShellRoot가 이미 창 배율(ShellScale)을 걸어 이 화면의 ActualWidth는 배율 전 크기보다 작다.
        // 조건은 창 크기(배율 전)로 판정하고, 이미 걸린 배율은 한 번 더 곱하지 않는다(안 그러면 1920×1032에서 1.15×1.06이 된다).
        double inherited = InheritedScale();
        double w = ActualWidth * inherited, h = ActualHeight * inherited;
        if (w <= 0 || h <= 0) return;

        double scale = ShellScale.GetScale(w, h) / inherited;
        StartScaledRoot.LayoutTransform = new ScaleTransform(scale, scale);

        double side = w <= 1500 ? 28 : 32;
        double top = h <= 860 ? 16 : w <= 1500 ? 25 : 32;
        double gap = h > 1100 ? 28 : h >= 861 ? 20 : h >= 1 && h <= 860 ? 12 : 28;
        bool short820 = h <= 820;
        bool narrow1400 = w <= 1400;

        StartupContent.Margin = new Thickness(side, top, side, 24);
        StartTopLine.Padding = new Thickness(0, 0, 0, short820 ? 16 : 22);
        StartTitleRow.Margin = new Thickness(0, gap, 0, 0);
        StartFirstUseBand.Margin = new Thickness(0, gap, 0, 0);
        StartFirstUseBand.Padding = new Thickness(narrow1400 ? 12 : 16, 10, narrow1400 ? 12 : 16, 10);
        StartFirstUseButton.Margin = new Thickness(narrow1400 ? 14 : 20, 0, 0, 0);

        // 카드 Button의 사방 Margin 7을 패널 Margin으로 상쇄해 띠 사이 간격이 gap과 같게 한다.
        StartupCardsPanel.Margin = new Thickness(-7, gap - 7, -7, -7);
        foreach (var card in StartupCardsPanel.Children.OfType<Button>()) card.MinHeight = short820 ? 100 : 110;

        bool stackBottom = ActualWidth / scale - side * 2 < 690;
        StartSavedColumn.Width = new GridLength(stackBottom ? 1 : 1.55, GridUnitType.Star);
        StartBottomGapColumn.Width = new GridLength(stackBottom ? 0 : 24);
        StartExampleColumn.Width = stackBottom ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        StartExampleColumn.MinWidth = stackBottom ? 0 : 330;
        Grid.SetColumn(StartExamplePanel, stackBottom ? 0 : 2);
        Grid.SetRow(StartExamplePanel, stackBottom ? 1 : 0);
        StartExamplePanel.Margin = new Thickness(0, stackBottom ? gap : 0, 0, 0);
        StartBottomGrid.Margin = new Thickness(0, gap, 0, 0);
        StartSavedPanel.MinHeight = short820 ? 275 : 320;
        StartSavedEmpty.Margin = short820 ? new Thickness(25) : new Thickness(26, 40, 26, 40);
        ExampleArtViewbox.Height = short820 ? 175 : w <= 1500 ? 200 : 230;
        StartExampleTextBorder.Padding = short820 ? new Thickness(17, 13, 17, 13) : new Thickness(20, 17, 20, 17);
        StartFooter.Margin = new Thickness(0, gap, 0, 0);
    }
}
