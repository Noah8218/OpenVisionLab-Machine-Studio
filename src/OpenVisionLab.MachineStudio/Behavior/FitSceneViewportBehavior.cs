using System.Windows;
using System.Windows.Controls.Primitives;
using Microsoft.Xaml.Behaviors;
using OpenVisionLab.MachineStudio.View.Scene;

namespace OpenVisionLab.MachineStudio.Behavior;

public sealed class FitSceneViewportBehavior : Behavior<ButtonBase>
{
    public static readonly DependencyProperty SceneViewportProperty =
        DependencyProperty.Register(
            nameof(SceneViewport),
            typeof(IMachineSceneView),
            typeof(FitSceneViewportBehavior),
            new PropertyMetadata(null));

    /// <summary>3D 미리보기 뷰. 보이는 동안에는 SceneViewport 대신 이 뷰를 화면에 맞춘다.</summary>
    public static readonly DependencyProperty Scene3DViewportProperty =
        DependencyProperty.Register(
            nameof(Scene3DViewport),
            typeof(IMachineSceneView),
            typeof(FitSceneViewportBehavior),
            new PropertyMetadata(null));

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
        // 3D는 기본 각도로 되돌리고 맞춘다(장비 배치 [맞춤]과 같음). 보이는 쪽만 옮긴다.
        if (Scene3DViewport is { IsVisible: true } preview) preview.FitToLayout();
        else SceneViewport?.FitToLayout();
    }
}
