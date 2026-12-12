using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

public partial class SequenceStepTemplateDialog : Window
{
    private SequenceEditorViewModel? _axisEditor;

    public SequenceStepTemplateDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += OnClosed;
        SizeChanged += OnSizeChanged;
        SourceInitialized += OnSourceInitialized;
    }

    // 창 바깥 투명 여백(XAML Margin 14, 그림자 자리). 보이는 카드 기준 폭 900 · 소유 창과의 간격은 시안 dialog.wide · max-height(100vh - 60)를 따른다.
    private const double ShadowMargin = 14, CardWidth = 900, OwnerGapX = 20, OwnerGapY = 30;

    // 보이기 전에 폭 · 높이 상한을 소유 창에 맞춘다. 예전에는 WindowStartupLocation=CenterOwner가 내용이 다 자라기 전 높이로 자리를 잡아
    // 창 위쪽이 소유 창 가운데쯤에 놓였고, 내용이 자라며 아래가 소유 창 밖으로 나갔다(2026-12-05 사용자 지적). 자리는 OnSizeChanged가 정한다.
    private void OnSourceInitialized(object? sender, EventArgs args)
    {
        if (OwnerClientBounds() is not { } owner) return;
        Width = Math.Max(320, Math.Min(CardWidth, owner.Width - 2 * OwnerGapX)) + 2 * ShadowMargin;
        MaxHeight = Math.Max(240, owner.Height - 2 * OwnerGapY) + 2 * ShadowMargin;
        CenterOnOwner(owner);
    }

    private void OnSignalAnalogDestinationsVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is not true) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (SignalAnalogDestinations.IsVisible) SignalStepAuthoring.BringIntoView();
        });
    }

    private Rect? OwnerClientBounds() => OwnerClientBounds(Owner);

    /// <summary>소유 창 안쪽 영역(화면 DIP). 화면에 그려지는 창은 안쪽 영역 원점을, 표시 원본 없이 HWND만 있는 창(숨은 셸 시험)은 창 사각형 원점을 쓴다.</summary>
    internal static Rect? OwnerClientBounds(Window? owner)
    {
        if (owner is null || owner.ActualWidth <= 0 || owner.ActualHeight <= 0) return null;
        var dpi = VisualTreeHelper.GetDpi(owner);
        if (PresentationSource.FromVisual(owner) is not null)
        {
            var origin = owner.PointToScreen(new Point(0, 0));
            return new Rect(origin.X / dpi.DpiScaleX, origin.Y / dpi.DpiScaleY, owner.ActualWidth, owner.ActualHeight);
        }
        var handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return null;
        return new Rect(rect.Left / dpi.DpiScaleX, rect.Top / dpi.DpiScaleY, owner.ActualWidth, owner.ActualHeight);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);

    private void CenterOnOwner(Rect owner)
    {
        double width = ActualWidth > 0 ? ActualWidth : Width, height = ActualHeight > 0 ? ActualHeight : Math.Min(MaxHeight, owner.Height);
        Left = owner.Left + Math.Max(0, (owner.Width - width) / 2);
        Top = owner.Top + Math.Max(0, (owner.Height - height) / 2);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (_axisEditor is not null)
        {
            _axisEditor.AxisStepAdded -= OnAxisStepAdded;
            _axisEditor.CameraStepAdded -= OnCameraStepAdded;
            _axisEditor.SignalStepAdded -= OnSignalStepAdded;
            _axisEditor.SubsequenceStepAdded -= OnSubsequenceStepAdded;
            _axisEditor.UnitStepAdded -= OnUnitStepAdded;
            _axisEditor.TransferStepAdded -= OnTransferStepAdded;
            _axisEditor.WorkpieceStepAdded -= OnWorkpieceStepAdded;
            _axisEditor.RobotStepKindAdded -= OnRobotStepKindAdded;
        }
        _axisEditor = args.NewValue as SequenceEditorViewModel;
        if (_axisEditor is not null)
        {
            _axisEditor.AxisStepAdded += OnAxisStepAdded;
            _axisEditor.CameraStepAdded += OnCameraStepAdded;
            _axisEditor.SignalStepAdded += OnSignalStepAdded;
            _axisEditor.SubsequenceStepAdded += OnSubsequenceStepAdded;
            _axisEditor.UnitStepAdded += OnUnitStepAdded;
            _axisEditor.TransferStepAdded += OnTransferStepAdded;
            _axisEditor.WorkpieceStepAdded += OnWorkpieceStepAdded;
            _axisEditor.RobotStepKindAdded += OnRobotStepKindAdded;
        }
    }

    private void OnClosed(object? sender, EventArgs args)
    {
        if (_axisEditor is not null)
        {
            _axisEditor.AxisStepAdded -= OnAxisStepAdded;
            _axisEditor.CameraStepAdded -= OnCameraStepAdded;
            _axisEditor.SignalStepAdded -= OnSignalStepAdded;
            _axisEditor.SubsequenceStepAdded -= OnSubsequenceStepAdded;
            _axisEditor.UnitStepAdded -= OnUnitStepAdded;
            _axisEditor.TransferStepAdded -= OnTransferStepAdded;
            _axisEditor.WorkpieceStepAdded -= OnWorkpieceStepAdded;
            _axisEditor.RobotStepKindAdded -= OnRobotStepKindAdded;
        }
        _axisEditor = null;
        DataContextChanged -= OnDataContextChanged;
        Closed -= OnClosed;
        SizeChanged -= OnSizeChanged;
        SourceInitialized -= OnSourceInitialized;
    }

    // 내용 높이가 바뀌면(처음 그릴 때 · 접힌 작성 칸을 펼칠 때) 시안 모달 대화상자처럼 소유 창 가운데에 다시 둔다. 높이 상한 덕분에 창은 소유 창을 넘지 않는다.
    private void OnSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (OwnerClientBounds() is { } owner) CenterOnOwner(owner);
    }

    private void OnAxisStepAdded(object? sender, EventArgs args) => Close();
    private void OnCameraStepAdded(object? sender, EventArgs args) => Close();
    private void OnSignalStepAdded(object? sender, EventArgs args) => Close();
    private void OnSubsequenceStepAdded(object? sender, EventArgs args) => Close();
    private void OnUnitStepAdded(object? sender, EventArgs args) => Close();
    private void OnTransferStepAdded(object? sender, EventArgs args) => Close();
    private void OnWorkpieceStepAdded(object? sender, EventArgs args) => Close();
    private void OnRobotStepKindAdded(object? sender, EventArgs args) => Close();

    private void CloseDialog(object sender, RoutedEventArgs args) => Close();
}
