using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Inspector;

public partial class CameraImageSourceView : UserControl
{
    public static readonly DependencyProperty CaptureSectionProperty = DependencyProperty.Register(nameof(CaptureSection), typeof(int), typeof(CameraImageSourceView), new PropertyMetadata(-1));

    // Presentation section only; every instance binds to the existing camera-scoped draft owner.
    public int CaptureSection { get => (int)GetValue(CaptureSectionProperty); set => SetValue(CaptureSectionProperty, value); }

    public static readonly DependencyProperty ShowsCaptureFooterProperty = DependencyProperty.Register(nameof(ShowsCaptureFooter), typeof(bool), typeof(CameraImageSourceView), new PropertyMetadata(true));

    // 3단계 비전 설정은 판정 규칙 아래 바닥(MmiJudgeRuleFooter) 한 벌이 변동 초안까지 저장 · 복원하므로(시안 r50RuleFooter) 이 구역의 바닥을 숨긴다.
    public bool ShowsCaptureFooter { get => (bool)GetValue(ShowsCaptureFooterProperty); set => SetValue(ShowsCaptureFooterProperty, value); }

    private IStudioImageSets? _imageSets;

    public CameraImageSourceView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => FillImageSetSource();
        ImageSourceKindOptions.Loaded += OnInspectionSourceComboLoaded;
        CameraSourcePixelFormatComboBox.Loaded += OnInspectionSourceComboLoaded;
    }

    internal void ShowApprovedHeightSettings() => (ImageSetSourceHost.Content as IStudioImageSetSourceView)?.ShowApprovedHeightSettings();

    private void FillImageSetSource()
    {
        var owner = (DataContext as CameraCommissioningViewModel)?.ImageSets;
        if (ReferenceEquals(owner, _imageSets)) return;
        _imageSets = owner;
        ImageSetSourceHost.Content = owner?.CreateView(StudioImageSetView.Source);
    }

    private void OnInspectionSourceComboLoaded(object sender, RoutedEventArgs e)
    {
        if (CaptureSection != 0 || Parent is not Expander { Name: "InspectionCameraCaptureSetupExpander" } || sender is not ComboBox combo) return;
        combo.ApplyTemplate();
        if (combo.Template?.FindName("Tg", combo) is not ToggleButton toggle) return;

        // Keep the pointer surface on the inspection camera card instance.
        toggle.SetCurrentValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        toggle.SetCurrentValue(VerticalAlignmentProperty, VerticalAlignment.Stretch);
    }
}
