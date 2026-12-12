using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>
/// 역할: 장치 속성 인라인 폼의 수치 칸에서 ↑/↓ = ±1, Shift+↑/↓ = ±10으로 값을 바꾼다(소수 둘째 자리 반올림).
/// 흐름: PreviewKeyDown → Step으로 새 문자열 계산 → TextBox.Text 기록 → Text 바인딩(UpdateSourceTrigger=PropertyChanged)이 EquipmentInspectorField.Value를 갱신해 그 setter의 변경 알림으로 바로 반영된다.
/// 상태: 없음. DataContext가 IsNumeric인 EquipmentInspectorField일 때만 동작하고, 숫자가 아닌 문자열이면 키를 처리하지 않는다.
/// 연관 클래스: <see cref="EquipmentInspectorField"/>, EquipmentOutlineView.
/// </summary>
public static class NumericStepKeyBehavior
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(NumericStepKeyBehavior), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.PreviewKeyDown -= OnPreviewKeyDown;
        if (e.NewValue is true) box.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: EquipmentInspectorField { IsNumeric: true } } box) return;
        if (e.Key is not (Key.Up or Key.Down)) return;
        var next = Step(box.Text, e.Key == Key.Up ? 1 : -1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        if (next is null) return;
        box.Text = next;
        box.CaretIndex = box.Text.Length;
        e.Handled = true;
    }

    /// <summary>현재 문자열에 ±1(Shift면 ±10)을 더해 소수 둘째 자리로 반올림한다. 숫자가 아니면 null.</summary>
    internal static string? Step(string text, int direction, bool shift)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) || !double.IsFinite(value)) return null;
        var result = Math.Round(value + direction * (shift ? 10 : 1), 2, MidpointRounding.AwayFromZero);
        return result.ToString("0.##", CultureInfo.CurrentCulture);
    }
}
