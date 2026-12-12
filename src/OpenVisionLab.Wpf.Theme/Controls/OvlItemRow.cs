using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 목록 · 트리 줄의 내용 = 아이콘 칸 + 이름(Title) + 옅은 보조 줄(Subtitle) + 오른쪽 끝 내용(Trailing: 배지 · [⋯]). ItemTemplate · HierarchicalDataTemplate 안에 둔다.
///   줄 바탕(올림 list-hover · 고름 panel)과 키보드 포커스 고리는 담는 칸(ListBoxItem · TreeViewItem 암시적 스타일, TC-1)이 그린다. 이 컨트롤은 줄 높이(Ovl.Size.Row.Item 40)와 내용을 맡는다.
/// 흐름: 시각 부모가 정해지면 가장 가까운 ListBoxItem · TreeViewItem을 찾아
///   (1) IsSelected를 그 칸의 IsSelected에 단방향으로 묶는다(화면이 IsSelected를 직접 주었으면 묶지 않음) → 고르면 아이콘 칸 accent-tint · 아이콘 cta-bg · 이름 600.
///   (2) 그 칸에 자동화 이름이 없으면 AutomationProperties.Name을 Title에 묶는다 → 데이터 개체의 형식 이름 대신 "X축 서보"가 읽힌다. 보조 줄은 HelpText로 묶는다.
/// 상태: 꺼짐(IsEnabled false, 칸에서 상속)이면 글 · 아이콘이 dis-fg. Icon이 없으면 아이콘 칸을 접는다. Subtitle이 비면 보조 줄을 접는다.
/// 선택(TC-4b, 2026-12-05): TitleWrapping = Wrap이면 이름을 한 줄로 자르지 않고 어절 단위로 줄을 바꾼다(ovl:OvlText.PhraseWrap). 기본 NoWrap은 예전처럼 "…"로 자른다.
///   SubtitleContent가 있으면 보조 줄(Subtitle) 자리에 그 내용을 보인다(고른 줄의 초안 값처럼 색 · 굵기가 다른 줄). 자동화 도움말은 계속 Subtitle 글이다.
/// 템플릿의 이름 있는 요소: IconBox(Border), Glyph(OvlIcon), TitleText, SubtitleText(TextBlock), SubtitlePresenter, TrailingPresenter(ContentPresenter).
/// </summary>
public class OvlItemRow : Control
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(string), typeof(OvlItemRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(OvlItemRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(OvlItemRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty TrailingProperty = DependencyProperty.Register(
        nameof(Trailing), typeof(object), typeof(OvlItemRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(OvlItemRow), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty TitleWrappingProperty = DependencyProperty.Register(
        nameof(TitleWrapping), typeof(TextWrapping), typeof(OvlItemRow), new FrameworkPropertyMetadata(TextWrapping.NoWrap, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SubtitleContentProperty = DependencyProperty.Register(
        nameof(SubtitleContent), typeof(object), typeof(OvlItemRow), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private FrameworkElement? _container;
    private bool _selectionLinked;
    private bool _nameLinked;
    private bool _helpLinked;

    static OvlItemRow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlItemRow), new FrameworkPropertyMetadata(typeof(OvlItemRow)));
        FocusableProperty.OverrideMetadata(typeof(OvlItemRow), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(OvlItemRow), new FrameworkPropertyMetadata(false));
    }

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Subtitle { get => (string?)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }
    public object? Trailing { get => GetValue(TrailingProperty); set => SetValue(TrailingProperty, value); }

    /// <summary>이름 줄바꿈. NoWrap(기본)은 한 줄 + "…", Wrap은 어절 단위로 줄을 바꾼다.</summary>
    public TextWrapping TitleWrapping { get => (TextWrapping)GetValue(TitleWrappingProperty); set => SetValue(TitleWrappingProperty, value); }

    /// <summary>보조 줄 자리에 Subtitle 글 대신 보일 내용. null이면 Subtitle 글을 보인다.</summary>
    public object? SubtitleContent { get => GetValue(SubtitleContentProperty); set => SetValue(SubtitleContentProperty, value); }

    /// <summary>담는 칸이 골라졌는지. 보통은 담는 칸에 자동으로 묶인다.</summary>
    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    /// <summary>지금 묶인 담는 칸(ListBoxItem · TreeViewItem). 없으면 null.</summary>
    public FrameworkElement? Container => _container;

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        LinkContainer();
    }

    protected override void OnVisualParentChanged(DependencyObject oldParent)
    {
        base.OnVisualParentChanged(oldParent);
        LinkContainer();
    }

    private void LinkContainer()
    {
        var container = FindContainer();
        if (ReferenceEquals(container, _container)) return;
        Unlink();
        _container = container;
        if (container is null) return;

        DependencyProperty selected = container is TreeViewItem ? TreeViewItem.IsSelectedProperty : ListBoxItem.IsSelectedProperty;
        if (_selectionLinked || ReadLocalValue(IsSelectedProperty) == DependencyProperty.UnsetValue)
        {
            SetBinding(IsSelectedProperty, new Binding { Source = container, Path = new PropertyPath(selected), Mode = BindingMode.OneWay });
            _selectionLinked = true;
        }
        if (container.ReadLocalValue(AutomationProperties.NameProperty) == DependencyProperty.UnsetValue)
        {
            container.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(Title)) { Source = this, TargetNullValue = string.Empty });
            _nameLinked = true;
        }
        if (container.ReadLocalValue(AutomationProperties.HelpTextProperty) == DependencyProperty.UnsetValue)
        {
            container.SetBinding(AutomationProperties.HelpTextProperty, new Binding(nameof(Subtitle)) { Source = this, TargetNullValue = string.Empty });
            _helpLinked = true;
        }
    }

    private void Unlink()
    {
        if (_container is null) return;
        if (_selectionLinked) BindingOperations.ClearBinding(this, IsSelectedProperty);
        if (_nameLinked) BindingOperations.ClearBinding(_container, AutomationProperties.NameProperty);
        if (_helpLinked) BindingOperations.ClearBinding(_container, AutomationProperties.HelpTextProperty);
        _nameLinked = false;
        _helpLinked = false;
        _container = null;
    }

    // 가장 가까운 목록 · 트리 칸. 다른 ItemsControl을 먼저 만나면(줄 안의 작은 목록) 거기서 멈춘다.
    private FrameworkElement? FindContainer()
    {
        DependencyObject? node = VisualTreeHelper.GetParent(this);
        while (node is not null)
        {
            if (node is ListBoxItem or TreeViewItem) return (FrameworkElement)node;
            if (node is ItemsControl) return null;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }
}
