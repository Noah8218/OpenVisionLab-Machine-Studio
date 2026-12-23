using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Inspector;

public partial class RightToolRegionView : UserControl
{
    // 시안 v26 E23: 1단계 [스텝] 모드에서 숨긴 장치 속성 요소와 숨기기 전 로컬 Visibility 값(없으면 UnsetValue, 바인딩이면 그 바인딩).
    private readonly Dictionary<UIElement, object> _hiddenForStepMode = new();
    private ShellNavigationViewModel? _stepModeNavigation;

    public RightToolRegionView()
    {
        // 이 열의 스텝 검사기 둘(2. 시퀀스 편집 · 1단계 [스텝] 모드)은 첫 화면에 보이지 않는다. 앱 시작 중이면 그 내용을 처음 보일 때로 미룬다.
        Sequence.SequenceInspectorStartup.DeferContentScope++;
        try { InitializeComponent(); }
        finally { Sequence.SequenceInspectorStartup.DeferContentScope--; }
        Loaded += (_, _) => HookFieldNavigation(); // 시안 v24 E11 · E12 · E21 · E22: 목차 · 칸 검색 · 입력 키 규칙(RightToolRegionView.FieldNavigation.cs)
        void LoadInspectionSetup() => InspectionSetupHost.Content = (DataContext as MainViewModel)?.InspectionLink?.CreateSetupView();
        var inspectionSetup = new Startup.StartupDeferredView(InspectionSetupHost, LoadInspectionSetup);
        DataContextChanged += (_, e) =>
        {
            if (_stepModeNavigation is not null) _stepModeNavigation.PropertyChanged -= OnStepModeNavigationChanged;
            if (inspectionSetup.IsCreated) LoadInspectionSetup();
            _stepModeNavigation = (e.NewValue as MainViewModel)?.Navigation;
            if (_stepModeNavigation is not null) _stepModeNavigation.PropertyChanged += OnStepModeNavigationChanged;
            ApplyEquipmentStepMode();
        };
        // 시안 v26 L03: 장비 속성 칸에 포커스가 가면 목록의 고른 행 아래 줄이 그 칸 이름 · 값을 강조해 보인다.
        AddHandler(System.Windows.Input.Keyboard.GotKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) => SetFocusedInspectorField(e.NewFocus as DependencyObject)), true);
        AddHandler(System.Windows.Input.Keyboard.LostKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is not DependencyObject next || !IsAncestorOf(next)) SetFocusedInspectorField(null);
        }), true);
    }

    private void OnStepModeNavigationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellNavigationViewModel.IsEquipmentStepList)) ApplyEquipmentStepMode();
    }

    /// <summary>
    /// 시안 v26 E23: [스텝] 모드에서는 같은 열의 장치 속성(머리 · 안내 · 본문 · 적용 줄)을 숨기고 스텝 칸(EquipmentStepPanel)만 남긴다.
    /// 그 요소들은 스타일 트리거로 보임이 정해지므로 로컬 값으로 덮고, 모드를 나가면 원래 로컬 값(바인딩 포함)을 되돌린다.
    /// </summary>
    private void ApplyEquipmentStepMode()
    {
        bool stepMode = _stepModeNavigation?.IsEquipmentStepList == true;
        if (EquipmentStepPanel.Parent is not Grid root) return;
        if (stepMode)
        {
            foreach (UIElement child in root.Children)
            {
                if (ReferenceEquals(child, EquipmentStepPanel) || ReferenceEquals(child, SequenceStepInspector) || _hiddenForStepMode.ContainsKey(child)) continue;
                var local = child.ReadLocalValue(VisibilityProperty);
                _hiddenForStepMode[child] = local is System.Windows.Data.BindingExpressionBase expression ? expression.ParentBindingBase : local;
                child.Visibility = Visibility.Collapsed;
            }
            return;
        }
        foreach (var (child, local) in _hiddenForStepMode)
        {
            if (local == DependencyProperty.UnsetValue) child.ClearValue(VisibilityProperty);
            else if (local is System.Windows.Data.BindingBase binding) System.Windows.Data.BindingOperations.SetBinding(child, VisibilityProperty, binding);
            else child.SetValue(VisibilityProperty, local);
        }
        _hiddenForStepMode.Clear();
    }

    private void SetFocusedInspectorField(DependencyObject? focused)
    {
        if (DataContext is not MainViewModel main) return;
        EquipmentInspectorField? field = null;
        for (var node = focused; node is not null && !ReferenceEquals(node, this); node = VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
        {
            if (node is FrameworkElement { DataContext: EquipmentInspectorField found }) { field = found; break; }
        }
        main.Layout.FocusInspectorFieldCommand.Execute(new MachineLayoutViewModel.InspectorFocus(main.Navigation.IsEquipmentWorkspace, field));
    }

    private void OnEquipmentChoiceLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: EquipmentInspectorField { Id: "target" } } combo) return;

        combo.ApplyTemplate();
        if (combo.Template?.FindName("Tg", combo) is not ToggleButton toggle) return;

        // Fill the sensor target field with the existing transparent Ovl click surface.
        toggle.SetCurrentValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        toggle.SetCurrentValue(VerticalAlignmentProperty, VerticalAlignment.Stretch);
    }

    // Keep short device IDs intact when the display name needs trimming.
    private void OnEquipmentInspectorHeaderLayoutChanged(object sender, RoutedEventArgs e)
    {
        if (!EquipmentInspectorIdentity.IsVisible || EquipmentInspectorIdentity.ActualWidth <= 0) return;
        double TextWidth(TextBlock text, string value) => new FormattedText(value, CultureInfo.CurrentUICulture, text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, text.Foreground,
            VisualTreeHelper.GetDpi(text).PixelsPerDip).WidthIncludingTrailingWhitespace;
        var idWidth = 0d;
        // 둘째 칸에는 화면 태그(v26 L02)를 보인다. 부품 ID 글은 숨겨 두었다(2026-12-03 사용자 지시).
        var second = EquipmentInspectorTag.Visibility == Visibility.Visible && EquipmentInspectorTag.Text.Length > 0 ? EquipmentInspectorTag
            : EquipmentInspectorId.Visibility == Visibility.Visible ? EquipmentInspectorId : null;
        if (second is not null)
        {
            var titleWidth = TextWidth(EquipmentInspectorTitle, EquipmentInspectorTitle.Text);
            var naturalIdWidth = TextWidth(second, second.Text);
            var availableWidth = EquipmentInspectorIdentity.Parent is Grid header ? header.ColumnDefinitions[1].ActualWidth : EquipmentInspectorIdentity.ActualWidth;
            var available = Math.Max(0, availableWidth - second.Margin.Left);
            idWidth = Math.Min(naturalIdWidth, Math.Max(0, available - Math.Min(48, titleWidth)));
            idWidth = Math.Ceiling(idWidth) + second.Margin.Left;
        }
        var column = EquipmentInspectorIdentity.ColumnDefinitions[1];
        if (column.Width.IsAuto || Math.Abs(column.Width.Value - idWidth) > 0.01) column.Width = new GridLength(idWidth);
    }

    // Presentation-only navigation: focus the first visible field already marked by its binding.
    private void OnInspectorErrorClick(object sender, RoutedEventArgs e)
    {
        FocusError(this);
        static bool FocusError(DependencyObject parent)
        {
            if (parent is Control { IsVisible: true, IsEnabled: true, Tag: true or string { Length: > 0 } } field && field is TextBox or ComboBox)
            {
                field.BringIntoView();
                field.Focus();
                return true;
            }
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
                if (FocusError(VisualTreeHelper.GetChild(parent, index))) return true;
            return false;
        }
    }


}
