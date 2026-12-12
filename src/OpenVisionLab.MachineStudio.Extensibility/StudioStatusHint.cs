using System.ComponentModel;
using System.Windows;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>
/// 시안 v26 R05 · V11: 화면에 늘 보이던 설명 줄 대신, 컨트롤에 마우스가 올라가거나 키보드 포커스가 가면
/// 하단 상태 줄 왼쪽에 그 컨트롤의 한 줄 설명을 보인다. XAML에서는 <c>studio:StudioStatusHint.Text="…"</c> 하나만 붙인다.
/// 셸 상태 줄은 <see cref="Current"/>를 바인딩해 글이 있는 동안 원래 상태 글을 가린다.
/// </summary>
public static class StudioStatusHint
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(StudioStatusHint), new PropertyMetadata(null, OnTextChanged));

    private static readonly DependencyProperty IsAttachedProperty = DependencyProperty.RegisterAttached(
        "IsAttached", typeof(bool), typeof(StudioStatusHint), new PropertyMetadata(false));

    /// <summary>상태 줄이 바인딩하는 현재 도움말. 앱 창이 하나라 정적 인스턴스 하나를 쓴다.</summary>
    public static StudioStatusHintState Current { get; } = new();

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        if (!(bool)element.GetValue(IsAttachedProperty))
        {
            element.SetValue(IsAttachedProperty, true);
            element.MouseEnter += (_, _) => Current.Show(element, GetText(element));
            element.MouseLeave += (_, _) => Current.Hide(element);
            element.GotKeyboardFocus += (_, _) => Current.Show(element, GetText(element));
            element.LostKeyboardFocus += (_, _) => Current.Hide(element);
            // 단계 전환 등으로 컨트롤이 사라지면 MouseLeave가 오지 않으므로 보이지 않게 될 때도 지운다.
            element.IsVisibleChanged += (_, args) => { if (args.NewValue is false) Current.Hide(element); };
        }
        if (Current.IsOwner(element)) Current.Show(element, e.NewValue as string);
    }
}

/// <summary>상태 줄에 보일 도움말 글과 그 글을 낸 컨트롤. 다른 컨트롤이 글을 바꿨으면 앞 컨트롤의 Hide는 무시한다.</summary>
public sealed class StudioStatusHintState : INotifyPropertyChanged
{
    private WeakReference<UIElement>? _owner;
    private string _text = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text => _text;

    public bool HasText => _text.Length > 0;

    internal bool IsOwner(UIElement element) => _owner is { } owner && owner.TryGetTarget(out var current) && ReferenceEquals(current, element);

    internal void Show(UIElement owner, string? text)
    {
        _owner = new WeakReference<UIElement>(owner);
        Set(text?.Trim() ?? string.Empty);
    }

    internal void Hide(UIElement owner)
    {
        if (!IsOwner(owner)) return;
        _owner = null;
        Set(string.Empty);
    }

    private void Set(string text)
    {
        if (_text == text) return;
        var had = HasText;
        _text = text;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
        if (had != HasText) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasText)));
    }
}
