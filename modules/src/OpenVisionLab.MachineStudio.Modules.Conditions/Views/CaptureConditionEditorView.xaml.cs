using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 4단계 "촬영 조건" 탭 화면. 표시 상태는 모두 CaptureConditionEditorViewModel이 가진다.
/// 흐름: 화면이 보일 때마다 초안을 레시피에서 다시 읽는다(적용하지 않은 초안은 버려진다). 상태: 없음. 연관: CaptureConditionEditorViewModel.
/// </summary>
public partial class CaptureConditionEditorView : UserControl
{
    private object? _pending107Add;
    private ScrollViewer? _entryViewport;
    private double _entryOffset;

    private static readonly DependencyPropertyKey IsImageSetEntryPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(IsImageSetEntry), typeof(bool), typeof(CaptureConditionEditorView), new PropertyMetadata(false));

    public static readonly DependencyProperty IsImageSetEntryProperty = IsImageSetEntryPropertyKey.DependencyProperty;

    public bool IsImageSetEntry => (bool)GetValue(IsImageSetEntryProperty);

    /// <summary>안쪽 조건 목록(왼쪽 240 열)을 보일지. 실험·데이터 왼쪽 탐색기가 같은 목록을 보이면 false로 둔다.</summary>
    public static readonly DependencyProperty IsConditionListVisibleProperty =
        DependencyProperty.Register(nameof(IsConditionListVisible), typeof(bool), typeof(CaptureConditionEditorView), new PropertyMetadata(true));

    public bool IsConditionListVisible
    {
        get => (bool)GetValue(IsConditionListVisibleProperty);
        set => SetValue(IsConditionListVisibleProperty, value);
    }

    public CaptureConditionEditorView()
    {
        InitializeComponent();
        Loaded += (_, _) => Reload();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Reload(); };
        DataContextChanged += (_, _) => { if (IsVisible) Reload(); };
    }

    internal void AddFromImageSetWhenReady(CaptureConditionEditorViewModel owner, MachineProjectDocument project,
        Func<bool> isCurrent, Action onAdded)
    {
        if (_pending107Add is not null) return;
        var request = new CaptureConditionEditorViewModel.ImageSetEntry(project, isCurrent, () =>
        {
            onAdded();
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (!IsImageSetEntry || !IsVisible || !isCurrent()) return;
                CaptureConditionList.ScrollIntoView(owner.SelectedCondition);
                if (_entryViewport?.Content is Visual content && content.IsAncestorOf(this))
                    _entryViewport.ScrollToVerticalOffset(TransformToAncestor(content).Transform(new Point()).Y);
            });
        });
        _pending107Add = request;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!ReferenceEquals(_pending107Add, request)) return;
            try
            {
                if (IsLoaded && IsVisible && ReferenceEquals(DataContext, owner)) owner.AddFromImageSetCommand.Execute(request);
            }
            finally
            {
                _pending107Add = null;
            }
        });
    }

    internal void BeginImageSetEntry(ScrollViewer viewport)
    {
        _entryViewport = viewport;
        _entryOffset = viewport.VerticalOffset;
        SetValue(IsImageSetEntryPropertyKey, true);
        SetBinding(MaxHeightProperty, new Binding(nameof(ScrollViewer.ViewportHeight)) { Source = viewport });
    }

    internal void EndImageSetEntry()
    {
        BindingOperations.ClearBinding(this, MaxHeightProperty);
        SetValue(IsImageSetEntryPropertyKey, false);
        _entryViewport?.ScrollToVerticalOffset(_entryOffset);
        _entryViewport = null;
    }

    private void Reload()
    {
        if (_pending107Add is not null || DataContext is not CaptureConditionEditorViewModel owner) return;
        owner.ShownCommand.Execute(IsImageSetEntry);
    }
}
