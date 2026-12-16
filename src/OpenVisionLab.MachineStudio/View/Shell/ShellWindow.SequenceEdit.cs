using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Sequence;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 시안 v24(10 · 12차) 2. 시퀀스 편집의 고른 자리 편집 칸. 셸 위 덮개 층(SequenceEditOverlay)에 하나만 둔다.
/// <list type="bullet">
/// <item>여는 길: 흐름도 노드 · 트랙 블록 · 3D 번호의 연필 단추, 또는 그 스텝 더블클릭(스텝 표 행 포함). 고르기만 해서는 열지 않는다.</item>
/// <item>자리: 고른 곳과 같은 칸 안에서 고른 곳을 가리지 않는 쪽(흐름도 · 3D 오른쪽 → 왼쪽 → 아래 → 위, 트랙 · 표 아래 → 위 → 오른쪽 → 왼쪽).
/// 칸이 작아 모두 가리면 창 안 어디든. 머리를 끌면 그 자리에 둔다.</item>
/// <item>닫힘: 닫기 · Esc(연필로 초점 복귀), 다른 스텝을 고를 때, 재생을 시작할 때, 단계를 떠날 때.</item>
/// </list>
/// </summary>
public partial class ShellWindow
{
    private FrameworkElement? _editCard;
    private string? _editStepId;
    private IInputElement? _editReturnFocus;
    private UIElement? _editFocusBeforePalette;
    private MainViewModel? _editOwner;

    internal bool IsSequenceStepEditorOpen => _editCard is { Visibility: Visibility.Visible };

    /// <summary>요소 좌표의 사각형을 창(덮개 층) 좌표로 바꾼다.</summary>
    /// 덮개 층은 셸 격자의 형제 요소라 상위가 아니다(TransformToAncestor는 쓸 수 없다).
    internal Rect ToOverlay(Visual element, Rect bounds) => element.TransformToVisual(SequenceEditOverlay).TransformBounds(bounds);

    /// <param name="anchor">고른 노드 · 블록 · 번호(덮개 좌표).</param>
    /// <param name="region">그 칸 전체(덮개 좌표). 편집 칸을 먼저 이 안에 둔다.</param>
    /// <param name="sideFirst">참이면 옆(오른쪽 → 왼쪽)을 먼저, 거짓이면 아래 → 위를 먼저 본다.</param>
    internal void OpenSequenceStepEditor(string stepId, Rect anchor, Rect region, bool sideFirst, IInputElement? returnFocus)
    {
        if (DataContext is not MainViewModel main || main.SequenceEditor.SelectedSequence is not { } sequence) return;
        if (main.SequenceEditor.SelectedStep?.Id != stepId) main.SequenceEditor.SelectStep(sequence.Id, stepId);
        // 적용하지 않은 변경 확인에서 [취소]를 고르면 선택이 바뀌지 않는다. 그때는 열지 않는다.
        if (main.SequenceEditor.SelectedStep?.Id != stepId) return;
        // 속성 열을 열어 두었으면 그 열에서 고친다(같은 칸이 두 번 보이지 않게, 시안 10차).
        if (WorkspaceDockHost.IsPaneVisible("sequence.inspector")) return;
        AttachSequenceEditOwner(main);
        if (_editCard is null)
        {
            if (OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.CreateEditCard() is not { } card) return;
            card.CloseRequested += (_, _) => CloseSequenceStepEditor(restoreFocus: true);
            card.MoveRequested += (_, delta) => MoveEditCard(delta);
            _editCard = (FrameworkElement)card;
            _editCard.SizeChanged += (_, _) => MoveEditCard(default);
            SequenceEditOverlay.Children.Add(_editCard);
        }
        _editStepId = stepId;
        _editReturnFocus = returnFocus;
        _editCard.DataContext = main;
        // 고른 자리 옆에 들어가도록 높이를 묶고 넘치면 칸 안에서 스크롤한다.
        _editCard.MaxHeight = GetEditCardMaxHeight();
        _editCard.Visibility = Visibility.Visible;
        _editCard.Measure(new Size(_editCard.Width, double.PositiveInfinity));
        PlaceEditCard(anchor, region, sideFirst);
        ((ISequenceEditCard)_editCard).FocusFirstField();
    }

    internal void CloseSequenceStepEditor(bool restoreFocus)
    {
        if (_editCard is null || _editCard.Visibility != Visibility.Visible) return;
        _editCard.Visibility = Visibility.Collapsed;
        _editStepId = null;
        _editFocusBeforePalette = null;
        if (restoreFocus && _editReturnFocus is UIElement { IsVisible: true } target) Keyboard.Focus(target);
        _editReturnFocus = null;
    }

    private void PlaceEditCard(Rect anchor, Rect region, bool sideFirst)
    {
        if (_editCard is null) return;
        double width = _editCard.Width, height = Math.Min(_editCard.DesiredSize.Height, _editCard.MaxHeight);
        var cardSize = new Size(width, height);
        double viewWidth = SequenceEditOverlay.ActualWidth, viewHeight = SequenceEditOverlay.ActualHeight;
        var candidates = new Dictionary<string, Point>
        {
            ["right"] = new(anchor.Right + 10, anchor.Top - 8),
            ["left"] = new(anchor.Left - width - 10, anchor.Top - 8),
            ["below"] = new(anchor.Left, anchor.Bottom + 6),
            ["above"] = new(anchor.Left, anchor.Top - height - 6)
        };
        var order = sideFirst ? new[] { "right", "left", "below", "above" } : new[] { "below", "above", "right", "left" };
        bool Hits(Point p) => !(p.X + width <= anchor.Left || p.X >= anchor.Right || p.Y + height <= anchor.Top || p.Y >= anchor.Bottom);
        static double Clamp(double value, double min, double max) => Math.Max(min, Math.Min(Math.Max(min, max), value));
        var fitsRegion = region.Height >= height + 8;
        var bounds = new[]
        {
            new Rect(new Point(Math.Max(8, region.Left + 4), fitsRegion ? region.Top + 4 : 56),
                new Point(Math.Min(viewWidth - width - 8, region.Right - width - 4), fitsRegion ? region.Bottom - height - 4 : viewHeight - height - 30)),
            new Rect(new Point(8, 56), new Point(Math.Max(8, viewWidth - width - 8), Math.Max(56, viewHeight - height - 30)))
        };
        Point? best = null;
        foreach (var area in bounds)
        {
            foreach (var key in order)
            {
                var c = candidates[key];
                var candidate = new Point(Math.Round(Clamp(c.X, area.Left, area.Right)), Math.Round(Clamp(c.Y, area.Top, area.Bottom)));
                var p = ConstrainEditCardPosition(candidate, cardSize);
                if (!Hits(p)) { best = p; break; }
                best ??= p;
            }
            if (best is { } found && !Hits(found)) break;
        }
        Canvas.SetLeft(_editCard, best!.Value.X);
        Canvas.SetTop(_editCard, best.Value.Y);
    }

    private double GetEditCardMaxHeight() => Math.Clamp(SequenceEditOverlay.ActualHeight - 96, 0, 560);

    private void OnSequenceEditOverlaySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_editCard is not { Visibility: Visibility.Visible } card) return;
        card.MaxHeight = GetEditCardMaxHeight();
        MoveEditCard(default);
    }

    private void MoveEditCard(Vector delta)
    {
        if (_editCard is not { Visibility: Visibility.Visible } card) return;
        var requested = new Point(Canvas.GetLeft(card), Canvas.GetTop(card)) + delta;
        var size = new Size(card.ActualWidth, Math.Min(card.ActualHeight, card.MaxHeight));
        var position = ConstrainEditCardPosition(requested, size);
        Canvas.SetLeft(card, position.X);
        Canvas.SetTop(card, position.Y);
    }

    private Point ConstrainEditCardPosition(Point position, Size size)
    {
        double right = Math.Max(0, SequenceEditOverlay.ActualWidth - size.Width);
        double bottom = Math.Max(0, SequenceEditOverlay.ActualHeight - size.Height);
        return new Point(Math.Clamp(position.X, 0, right), Math.Clamp(position.Y, Math.Min(40, bottom), bottom));
    }

    private void AttachSequenceEditOwner(MainViewModel main)
    {
        if (ReferenceEquals(_editOwner, main)) return;
        if (_editOwner is { } previous)
        {
            previous.SequenceEditor.PropertyChanged -= OnSequenceEditSourceChanged;
            previous.SequencePlayback.PropertyChanged -= OnSequenceEditSourceChanged;
            previous.Navigation.PropertyChanged -= OnSequenceEditSourceChanged;
        }
        _editOwner = main;
        main.SequenceEditor.PropertyChanged += OnSequenceEditSourceChanged;
        main.SequencePlayback.PropertyChanged += OnSequenceEditSourceChanged;
        main.Navigation.PropertyChanged += OnSequenceEditSourceChanged;
    }

    private void OnSequenceEditSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_editCard is not { Visibility: Visibility.Visible } card || _editOwner is not { } main) return;
        if (e.PropertyName == nameof(ShellNavigationViewModel.IsCommandPaletteOpen))
        {
            if (main.Navigation.IsCommandPaletteOpen)
            {
                _editFocusBeforePalette = card.IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
                if (card.IsMouseCaptureWithin) Mouse.Capture(null);
            }
            else
            {
                var target = _editFocusBeforePalette;
                _editFocusBeforePalette = null;
                if (target is { IsVisible: true, IsEnabled: true }) Keyboard.Focus(target);
            }
            return;
        }
        var close = e.PropertyName switch
        {
            nameof(SequenceEditorViewModel.SelectedStep) => main.SequenceEditor.SelectedStep?.Id != _editStepId,
            nameof(SequencePlaybackViewModel.IsPlaying) => main.SequencePlayback.IsPlaying,
            nameof(ShellNavigationViewModel.IsSequenceWorkspace) => !main.Navigation.IsSequenceWorkspace,
            nameof(ShellNavigationViewModel.IsInspectorOpen) => main.Navigation.IsInspectorOpen,
            _ => false
        };
        if (close) CloseSequenceStepEditor(restoreFocus: false);
    }
}
