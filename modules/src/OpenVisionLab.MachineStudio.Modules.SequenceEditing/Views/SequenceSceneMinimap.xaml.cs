using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 시안 v24(13차) 3D 미니맵 틀. 표면(<see cref="Surface"/>)은 셸이 3D 칸에서 꺼내 맡긴다.
/// 이 틀은 머리 단추 · 끌기 · 몸통 누름만 알리고, 자리 · 크기 계산과 표면 되돌리기는 셸(SequenceMinimapController)이 한다.
/// </summary>
public partial class SequenceSceneMinimap : UserControl
{
    private static readonly Geometry EnlargeIcon = Geometry.Parse("M15 3h6v6 M9 21H3v-6 M21 3l-7 7 M3 21l7-7");
    private static readonly Geometry ShrinkIcon = Geometry.Parse("M4 14h6v6 M20 10h-6V4 M14 10l7-7 M3 21l7-7");
    private Point? _dragOrigin;
    private bool _isLarge;

    public SequenceSceneMinimap()
    {
        InitializeComponent();
        ApplySizeLook();
    }

    public event EventHandler? RestoreRequested;
    public event EventHandler? SizeToggleRequested;
    public event EventHandler<Vector>? MoveRequested;

    /// <summary>맡은 3D 표면. null이면 비운다.</summary>
    public FrameworkElement? Surface
    {
        get => MinimapBody.Child as FrameworkElement;
        set => MinimapBody.Child = value;
    }

    public bool IsLarge
    {
        get => _isLarge;
        set
        {
            if (_isLarge == value) return;
            _isLarge = value;
            ApplySizeLook();
        }
    }

    /// <summary>다시 그린 뒤 단추 이름이 바뀌어도 초점은 크기 단추에 남긴다(시안 13차 확인 항목).</summary>
    public void FocusSizeButton() => MinimapSizeButton.Focus();

    private void ApplySizeLook()
    {
        var key = _isLarge ? "Seq.Minimap.Shrink" : "Seq.Minimap.Enlarge";
        var text = OpenVisionLanguageService.T(key);
        MinimapSizeIcon.Data = _isLarge ? ShrinkIcon : EnlargeIcon;
        MinimapSizeButton.ToolTip = text;
        AutomationProperties.SetName(MinimapSizeButton, text);
        // 크게 볼 때는 칸 비율을 따르므로 옮기지 않는다(시안 13차: 작게 볼 때만 머리를 끌어 옮긴다).
        MinimapHeader.Cursor = _isLarge ? Cursors.Arrow : Cursors.SizeAll;
        MinimapHeader.ToolTip = _isLarge ? null : OpenVisionLanguageService.T("Seq.Minimap.DragTip");
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke(this, EventArgs.Empty);
    private void OnSizeClick(object sender, RoutedEventArgs e) => SizeToggleRequested?.Invoke(this, EventArgs.Empty);

    private void OnBodyClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RestoreRequested?.Invoke(this, EventArgs.Empty);
    }

    // 미니맵 위 휠은 장면 배율도 흐름도 스크롤도 바꾸지 않는다.
    private void OnBodyWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_isLarge || e.OriginalSource is DependencyObject source && FindButton(source) is not null) return;
        _dragOrigin = e.GetPosition(Parent as IInputElement ?? this);
        MinimapHeader.CaptureMouse();
        e.Handled = true;
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragOrigin is not { } origin || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Parent as IInputElement ?? this);
        var delta = point - origin;
        if (delta.Length < 0.5) return;
        _dragOrigin = point;
        MoveRequested?.Invoke(this, delta);
    }

    private void OnHeaderMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragOrigin is null) return;
        _dragOrigin = null;
        MinimapHeader.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnHeaderLostCapture(object sender, MouseEventArgs e) => _dragOrigin = null;

    private static Button? FindButton(DependencyObject source)
    {
        for (var current = source; current is not null; current = current is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current))
            if (current is Button button) return button;
        return null;
    }
}
