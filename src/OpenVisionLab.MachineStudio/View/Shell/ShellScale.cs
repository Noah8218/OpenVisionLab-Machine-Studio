using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.View.Dialogs;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 역할: 시안의 창 크기별 배율 규칙(1 / 1.06 / 1.15 / 1.5)을 한 곳에서 계산하고, 띠(상태 줄 등)가 그 배율을 따르게 한다.
/// 흐름: FollowWindow=True인 요소가 Loaded에서 자기 표시 원본의 루트(실제 창에서는 Window, 숨은 셸에서는 HwndSource 루트)의 SizeChanged를 구독 → 루트 크기로 GetScale 계산 → LayoutTransform에 ScaleTransform 적용, Unloaded에서 구독 해제.
/// 상태: 정적 유틸리티이며 값을 저장하지 않는다. 요소별 구독 중인 루트는 첨부 속성(ScaledWindow)에만 보관하고 Unloaded에서 비운다.
/// 부모 LayoutTransform을 받지 않는 별도 루트(Popup · ContextMenu · ToolTip · 별도 대화상자 Window)는 정적 생성자에서 등록한 클래스 핸들러가 Loaded에서 같은 배율(소유 창 또는 MainWindow 기준)을 직접 적용한다.
/// 연관 클래스:
/// - RecipeStartView: 같은 규칙으로 자기 크기에서 배율 값만 받아 간다.
/// - StudioStatusBarView: 루트에 FollowWindow를 걸어 창 배율을 따른다.
/// </summary>
public static class ShellScale
{
    public static readonly DependencyProperty FollowWindowProperty = DependencyProperty.RegisterAttached(
        "FollowWindow", typeof(bool), typeof(ShellScale), new PropertyMetadata(false, OnFollowWindowChanged));

    private static readonly DependencyProperty ResizeHandlerProperty = DependencyProperty.RegisterAttached(
        "ResizeHandler", typeof(SizeChangedEventHandler), typeof(ShellScale));

    private static readonly DependencyProperty ScaledWindowProperty = DependencyProperty.RegisterAttached(
        "ScaledWindow", typeof(FrameworkElement), typeof(ShellScale));

    static ShellScale()
    {
        EventManager.RegisterClassHandler(typeof(ContextMenu), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnDetachedRootLoaded));
        EventManager.RegisterClassHandler(typeof(ToolTip), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnDetachedRootLoaded));
        // ComboBox · 하위 메뉴 팝업의 Child는 논리 부모가 Popup이다.
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnPopupChildLoaded));
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnDialogWindowLoaded));
    }

    private static double MainWindowScale() =>
        Application.Current?.MainWindow is { } main ? GetScale(main.ActualWidth, main.ActualHeight) : 1;

    private static void OnDetachedRootLoaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender) || sender is not FrameworkElement element) return;
        ApplyDetachedScale(element, MainWindowScale());
    }

    private static void ApplyDetachedScale(FrameworkElement element, double scale) =>
        element.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);

    // 팝업 자식은 팝업이 붙은 창의 배율을 따른다. MainWindow 기준이면 창이 여러 개일 때(시험 호스트 포함) 서랍 위치 계산(StudioTitleBar.UpdateFaultDrawerPlacement)과 배율이 어긋난다.
    private static void OnPopupChildLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Parent: Popup popup } element || !ReferenceEquals(e.OriginalSource, sender)) return;
        ApplyPopupChildScale(element, popup);
        // q98에서 Loaded 시점 한 번 계산만으로는 1920 서랍 Y=0이 그대로였다. 추정: 팝업 루트의 대상 배율은 Loaded 뒤에 들어가 그때는 1로 읽힌다. 입력 우선순위로 한 번 더 계산한다(같은 값이면 변화 없음).
        element.Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (element.IsLoaded) ApplyPopupChildScale(element, popup); });
    }

    public static readonly DependencyProperty MatchPopupScaleProperty = DependencyProperty.RegisterAttached(
        "MatchPopupScale", typeof(bool), typeof(ShellScale), new PropertyMetadata(false, OnMatchPopupScaleChanged));

    public static bool GetMatchPopupScale(ComboBox combo) => (bool)combo.GetValue(MatchPopupScaleProperty);
    public static void SetMatchPopupScale(ComboBox combo, bool value) => combo.SetValue(MatchPopupScaleProperty, value);

    private static void OnMatchPopupScaleChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not ComboBox combo) return;
        combo.DropDownOpened -= OnDropDownOpened;
        if (e.NewValue is true) combo.DropDownOpened += OnDropDownOpened;
    }

    private static void OnDropDownOpened(object? sender, EventArgs args)
    {
        if (sender is not ComboBox combo) return;
        combo.Dispatcher.InvokeAsync(() =>
        {
            if (combo.IsDropDownOpen && combo.Template?.FindName("PART_Popup", combo) is Popup { Child: FrameworkElement child } popup)
                ApplyPopupChildScale(child, popup);
        }, DispatcherPriority.Loaded);
    }

    private static void ApplyPopupChildScale(FrameworkElement element, Popup popup)
    {
        var owner = Window.GetWindow(popup.PlacementTarget ?? (DependencyObject)popup);
        // 창 없이 HwndSource에 얹힌 숨은 셸(덤프·시험 호스트)은 GetWindow가 null이다. 이때 MainWindow(없으면 1)로 가면 팝업만 배율 없이 열리므로 팝업 대상이 속한 루트 크기를 먼저 쓴다.
        double scale = owner is not null ? GetScale(owner.ActualWidth, owner.ActualHeight)
            : PresentationSource.FromVisual(popup.PlacementTarget ?? (Visual)popup)?.RootVisual is FrameworkElement { ActualWidth: > 0 } hostRoot ? GetScale(hostRoot.ActualWidth, hostRoot.ActualHeight)
            : MainWindowScale();
        // WPF Popup은 열릴 때 PlacementTarget에 걸린 배율(ShellRoot 1.15)을 팝업 루트(PopupRoot)에 LayoutTransform으로 이미 곱한다(q96 진단: 루트 1.15 · 자식 1.15 → 1.3225배로 서랍이 창보다 길어져 Y=0).
        // 그래서 루트가 이미 가진 배율을 뺀 나머지만 자식에 건다. 루트에 배율이 없으면(대상이 배율 밖이거나 배율 1일 때 열림) 기존대로 전체를 건다.
        double rootScale = PresentationSource.FromVisual(element)?.RootVisual is FrameworkElement { LayoutTransform: { } root } && root.Value.M11 > 0 ? root.Value.M11 : 1;
        // A ComboBox popup can still have the previous DPI while its owner has moved.
        // Match the anchor in physical pixels only on the same monitor.
        if ((popup.PlacementTarget as ComboBox ?? popup.TemplatedParent as ComboBox) is { } combo &&
            PresentationSource.FromVisual(combo) is System.Windows.Interop.HwndSource host &&
            PresentationSource.FromVisual(element) is System.Windows.Interop.HwndSource child)
        {
            var anchorDpi = VisualTreeHelper.GetDpi(combo).DpiScaleX;
            var popupDpi = VisualTreeHelper.GetDpi(element).DpiScaleX;
            if (anchorDpi != popupDpi && WindowWorkArea.MonitorPixels(host.Handle) == WindowWorkArea.MonitorPixels(child.Handle))
                scale *= anchorDpi / popupDpi;
        }
        ApplyDetachedScale(element, Math.Abs(scale - rootScale) < 0.001 ? 1 : scale / rootScale);
    }

    /// <summary>자체 ScaleRoot가 없는 별도 대화상자 창은 내용에 배율을 걸고, 크기가 고정된 창은 크기도 배율만큼 키운다. 셸 창과 ScaleRoot가 있는 창은 건드리지 않는다.</summary>
    private static void OnDialogWindowLoaded(object sender, RoutedEventArgs e)
    {
        // Floating bounds belong to AvalonDock's saved layout, not the ordinary dialog scale.
        if (sender is not Window window || window is ShellWindow or AvalonDock.Controls.LayoutFloatingWindowControl || window.Content is not FrameworkElement content || window.FindName("ScaleRoot") is not null) return;
        if (content.LayoutTransform is ScaleTransform || window.GetValue(DialogScaledProperty) is true) return;
        // AvalonDock 칸 경계 미리 보기 창은 막대 자리를 이미 셸 배율이 곱해진 화면 좌표로 정한다. 여기서 또 키우면 막대가 커서에서 밀린다(2026-12-05 사용자 재현).
        if (OpenVisionLab.Wpf.Docking.DockSplitterScale.IsResizePreviewWindow(window)) return;
        window.SetValue(DialogScaledProperty, true);
        var owner = window.Owner;
        double scale = owner is null ? MainWindowScale() : GetScale(owner.ActualWidth, owner.ActualHeight);
        if (scale != 1)
        {
            content.LayoutTransform = new ScaleTransform(scale, scale);
            if (window.SizeToContent != SizeToContent.WidthAndHeight)
            {
                if (window.SizeToContent == SizeToContent.Manual) { window.Width *= scale; window.Height *= scale; }
                window.MinWidth *= scale;
                window.MinHeight *= scale;
            }
        }

        WindowWorkArea.CenterOnOwnerAfterLayout(window);
    }

    private static readonly DependencyProperty DialogScaledProperty = DependencyProperty.RegisterAttached(
        "DialogScaled", typeof(bool), typeof(ShellScale));

    public static bool GetFollowWindow(DependencyObject element) => (bool)element.GetValue(FollowWindowProperty);

    public static void SetFollowWindow(DependencyObject element, bool value) => element.SetValue(FollowWindowProperty, value);

    /// <summary>폭 ≥3000 → 1.5, 폭 ≥1900 · 높이 ≥1000 → 1.15, 폭 1600~1899 → 1.06, 그 밖 1.</summary>
    public static double GetScale(double windowWidth, double windowHeight) =>
        windowWidth >= 3000 ? 1.5 : windowWidth >= 1900 && windowHeight >= 1000 ? 1.15 : windowWidth >= 1600 && windowWidth <= 1899 ? 1.06 : 1;

    private static void OnFollowWindowChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        if (!(bool)e.NewValue) return;
        element.Loaded += OnLoaded;
        element.Unloaded += OnUnloaded;
        if (element.IsLoaded) OnLoaded(element, new RoutedEventArgs());
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.GetValue(ScaledWindowProperty) is not null) return;
        if (PresentationSource.FromVisual(element)?.RootVisual is not FrameworkElement root) return;
        SizeChangedEventHandler handler = (_, _) => Apply(element, root);
        element.SetValue(ScaledWindowProperty, root);
        element.SetValue(ResizeHandlerProperty, handler);
        root.SizeChanged += handler;
        Apply(element, root);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.GetValue(ScaledWindowProperty) is FrameworkElement root && element.GetValue(ResizeHandlerProperty) is SizeChangedEventHandler handler) root.SizeChanged -= handler;
        element.ClearValue(ScaledWindowProperty);
        element.ClearValue(ResizeHandlerProperty);
    }

    private static void Apply(FrameworkElement element, FrameworkElement root)
    {
        double scale = GetScale(root.ActualWidth, root.ActualHeight);
        element.LayoutTransform = new ScaleTransform(scale, scale);
    }
}
