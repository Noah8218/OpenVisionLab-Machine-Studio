using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.Xaml.Behaviors;
using OpenVisionLab.MachineStudio.View.Scene;

namespace OpenVisionLab.MachineStudio.Behavior;

public sealed class ZoomSceneViewportBehavior : Behavior<ButtonBase>
{
    public static readonly DependencyProperty SceneViewportProperty =
        DependencyProperty.Register(
            nameof(SceneViewport),
            typeof(IMachineSceneView),
            typeof(ZoomSceneViewportBehavior),
            new PropertyMetadata(null));

    /// <summary>3D 미리보기 뷰. 보이는 동안에는 SceneViewport 대신 이 뷰를 확대·축소한다.</summary>
    public static readonly DependencyProperty Scene3DViewportProperty =
        DependencyProperty.Register(
            nameof(Scene3DViewport),
            typeof(IMachineSceneView),
            typeof(ZoomSceneViewportBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty WheelDeltaProperty =
        DependencyProperty.Register(
            nameof(WheelDelta),
            typeof(int),
            typeof(ZoomSceneViewportBehavior),
            new PropertyMetadata(120));

    public IMachineSceneView? SceneViewport
    {
        get => (IMachineSceneView?)GetValue(SceneViewportProperty);
        set => SetValue(SceneViewportProperty, value);
    }

    public IMachineSceneView? Scene3DViewport
    {
        get => (IMachineSceneView?)GetValue(Scene3DViewportProperty);
        set => SetValue(Scene3DViewportProperty, value);
    }

    public int WheelDelta
    {
        get => (int)GetValue(WheelDeltaProperty);
        set => SetValue(WheelDeltaProperty, value);
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.Click += OnClick;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.Click -= OnClick;
        base.OnDetaching();
    }

    private void OnClick(object sender, RoutedEventArgs e)
    {
        // 한 칸에 GL 3D와 2D가 겹쳐 있으면(평면 보기 · GL 실패 때 2D) 보이는 쪽만 확대 · 축소한다.
        if (Scene3DViewport is { IsVisible: true } preview) preview.ZoomAtCenter(WheelDelta);
        else SceneViewport?.ZoomAtCenter(WheelDelta);
    }
}
