using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 시안 v24(9 · 11 · 12차) 장치별 트랙. 장치마다 한 줄, 스텝은 예상 시간 구간의 블록이다.
/// <list type="bullet">
/// <item>블록을 누르면 그 스텝을 고르고 재생 헤드를 그 시작으로 옮긴다. 더블클릭은 편집 칸(<see cref="EditRequested"/>).</item>
/// <item>대기 스텝의 타임아웃 꼬리 끝 · 지연 스텝 끝 손잡이를 끌면 0.5 s 단위로 그 스텝 초안이 바뀐다(적용은 [변경 적용]).</item>
/// <item>눈금 · 재생 헤드를 끌면 재생 헤드가 움직이고, 놓으면 그 시점 스텝을 고른다.</item>
/// </list>
/// 그리기만 하는 요소라 스텝이 많아도 시각 트리가 커지지 않는다.
/// </summary>
public sealed class SequenceTrackCanvas : FrameworkElement
{
    private const double LabelWidth = 128, RulerHeight = 18, LaneHeight = 26, LeftGap = 10, RightGap = 14, HandleWidth = 8, PlayheadHalfWidth = 6;
    public static readonly DependencyProperty PlaybackProperty = DependencyProperty.Register(nameof(Playback), typeof(SequencePlaybackViewModel),
        typeof(SequenceTrackCanvas), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, OnPlaybackChanged));

    private enum DragKind { None, Scrub, Timeout, Delay }
    private DragKind _drag;
    private Rect? _pencilRect;
    private static readonly Geometry PencilGlyph = Geometry.Parse("M 3,17 L 3,21 L 7,21 L 18,10 L 14,6 Z M 14,6 L 17,3 L 21,7 L 18,10");
    private SequenceTimelineItem? _dragItem;
    private double _dragSeconds;
    private string? _hoverKey;

    public SequenceTrackCanvas()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ToolTipService.SetInitialShowDelay(this, 300);
        SnapsToDevicePixels = true;
        // 고른 칸 · 재생 위치 강조색(Ovl.cta-bg)을 OnRender에서 읽으므로 테마 모드 · 색상 팔레트가 바뀌면 다시 그린다.
        Common.AppearanceRedraw.Attach(this);
    }

    /// <summary>블록을 더블클릭하면 그 스텝의 편집 칸을 열어 달라고 알린다(인자: 스텝 ID, 블록 화면 위치).</summary>
    public event EventHandler<SequenceStepEditRequest>? EditRequested;

    public SequencePlaybackViewModel? Playback
    {
        get => (SequencePlaybackViewModel?)GetValue(PlaybackProperty);
        set => SetValue(PlaybackProperty, value);
    }

    /// <summary>고른 블록의 화면 사각형(연필 단추 · 편집 칸 자리용). 고른 스텝이 트랙에 없으면 null.</summary>
    public Rect? SelectedBlockBounds
    {
        get
        {
            if (Playback is not { SelectedStepId: { } id } playback) return null;
            var item = playback.Timeline.Items.FirstOrDefault(candidate => candidate.StepId == id && !candidate.IsNg)
                ?? playback.Timeline.Items.FirstOrDefault(candidate => candidate.StepId == id);
            return item is null ? null : BlockRect(playback.Timeline, item);
        }
    }

    private static void OnPlaybackChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        var canvas = (SequenceTrackCanvas)owner;
        if (e.OldValue is SequencePlaybackViewModel old)
        {
            old.TimelineChanged -= canvas.OnTimelineChanged;
            old.TimeChanged -= canvas.OnTimeChanged;
            old.PropertyChanged -= canvas.OnPlaybackPropertyChanged;
        }
        if (e.NewValue is SequencePlaybackViewModel playback)
        {
            playback.TimelineChanged += canvas.OnTimelineChanged;
            playback.TimeChanged += canvas.OnTimeChanged;
            playback.PropertyChanged += canvas.OnPlaybackPropertyChanged;
        }
        canvas.InvalidateMeasure();
        canvas.InvalidateVisual();
    }

    private void OnTimelineChanged(object? sender, EventArgs e) { InvalidateMeasure(); InvalidateVisual(); }
    private void OnTimeChanged(object? sender, EventArgs e) => InvalidateVisual();
    private void OnPlaybackPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SequencePlaybackViewModel.SelectedStepId) or nameof(SequencePlaybackViewModel.HasPendingDraft) or nameof(SequencePlaybackViewModel.IsPlaying)) InvalidateVisual();
        // 시안 v24(11차): 다른 칸에서 스텝을 고르면 트랙도 그 블록 줄까지 스크롤한다(바깥 화면은 그대로).
        if (e.PropertyName == nameof(SequencePlaybackViewModel.SelectedStepId))
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (IsVisible && SelectedBlockBounds is { } block) BringIntoView(new Rect(block.X, block.Y - 4, block.Width, block.Height + 8));
            });
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var lanes = Playback?.Timeline.Lanes.Count ?? 0;
        var width = double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width;
        return new Size(width, RulerHeight + Math.Max(1, lanes) * LaneHeight + 4);
    }

    private double TrackLeft => LabelWidth + LeftGap;
    private double TrackWidth => Math.Max(40, ActualWidth - TrackLeft - RightGap);
    private double X(SequenceTimeline timeline, double seconds) => TrackLeft + seconds / Math.Max(0.001, timeline.Total) * TrackWidth;
    private double Seconds(SequenceTimeline timeline, double x) => Math.Max(0, (x - TrackLeft) / TrackWidth * timeline.Total);

    private Rect BlockRect(SequenceTimeline timeline, SequenceTimelineItem item)
    {
        var lane = Math.Max(0, IndexOfLane(timeline, item.LaneId));
        double left = X(timeline, item.Start), right = X(timeline, item.End);
        return new Rect(left, RulerHeight + lane * LaneHeight + 4, Math.Max(3, right - left - 1), LaneHeight - 8);
    }

    private static int IndexOfLane(SequenceTimeline timeline, string laneId)
    {
        for (int index = 0; index < timeline.Lanes.Count; index++) if (timeline.Lanes[index].Id == laneId) return index;
        return -1;
    }

    private Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private bool IsDark => Res("Surface.Panel", Brushes.White) is SolidColorBrush { Color: var c } && (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) < 128;

    private Brush KindBrush(SequenceTimelineKind kind)
    {
        // 시안 v24 블록 색(밝음/어두움). 종류만 구분하고 상태 색(실패 · 경고)과 겹치지 않게 옅은 색을 쓴다.
        var dark = IsDark;
        var color = kind switch
        {
            SequenceTimelineKind.Move => dark ? "#1f4d40" : "#d6eadf",
            SequenceTimelineKind.Wait => dark ? "#4a3a1f" : "#f1e6cf",
            SequenceTimelineKind.Vision => dark ? "#3b2f57" : "#e5dcf3",
            SequenceTimelineKind.Branch => dark ? "#57262b" : "#f3d6d6",
            _ => dark ? "#24344f" : "#dbe6f3"
        };
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var panel = Res("Surface.Panel", Brushes.White);
        dc.DrawRectangle(panel, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (Playback is not { } playback) return;
        var timeline = playback.Timeline;
        var line = Res("Border.Subtle", Brushes.LightGray);
        var linePen = new Pen(line, 1);
        linePen.Freeze();
        var text = Res("Text.Primary", Brushes.Black);
        var muted = Res("Text.Secondary", Brushes.Gray);
        var faint = Res("Text.Tertiary", muted);
        var accent = Res("Ovl.cta-bg", Res("Accent.Primary", Brushes.Teal));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = Common.ThemeTypeface.Get(this, "Ovl.FontWeight.Label");
        FormattedText Text(string value, double size, Brush brush, double maxWidth = 0)
        {
            var formatted = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, brush, dpi) { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            if (maxWidth > 0) formatted.MaxTextWidth = maxWidth;
            return formatted;
        }

        if (timeline.IsEmpty)
        {
            dc.DrawText(Text(OpenVisionLanguageService.T("Seq.Track.Empty"), 12, muted, Math.Max(40, ActualWidth - 20)), new Point(10, 8));
            return;
        }

        // 눈금
        dc.DrawLine(linePen, new Point(0, RulerHeight - 0.5), new Point(ActualWidth, RulerHeight - 0.5));
        var step = timeline.Total > 20 ? 5 : timeline.Total > 8 ? 2 : 1;
        for (double second = 0; second <= timeline.Total + 1e-9; second += step)
        {
            var label = Text(second.ToString("0", CultureInfo.InvariantCulture) + " s", 10, faint);
            var x = X(timeline, second);
            // 0 s는 왼쪽 끝에서 잘리지 않게 오른쪽으로만 둔다(시안 11차). 재생 헤드는 처음에 0 s에 서 있으므로
            // 헤드 선과 위 삼각형(반폭 6 px) 오른쪽에서 글자를 시작한다(시각 QA P-06: 빨간 선이 "0"을 가렸다).
            dc.DrawText(label, new Point(second == 0 ? x + PlayheadHalfWidth + 2 : x - label.Width / 2, 2));
        }

        // 줄과 이름
        for (int lane = 0; lane < timeline.Lanes.Count; lane++)
        {
            var top = RulerHeight + lane * LaneHeight;
            dc.DrawLine(linePen, new Point(0, top + LaneHeight - 0.5), new Point(ActualWidth, top + LaneHeight - 0.5));
            var name = Text(timeline.Lanes[lane].Name, 11.5, muted, LabelWidth - 16);
            dc.DrawText(name, new Point(8, top + (LaneHeight - name.Height) / 2));
        }
        dc.DrawLine(linePen, new Point(LabelWidth - 0.5, 0), new Point(LabelWidth - 0.5, ActualHeight));

        // 컨베이어 구동 구간
        var runBrush = new SolidColorBrush(accent is SolidColorBrush a ? Color.FromArgb(72, a.Color.R, a.Color.G, a.Color.B) : Colors.LightBlue);
        runBrush.Freeze();
        foreach (var run in timeline.Runs)
        {
            var lane = IndexOfLane(timeline, run.LaneId);
            if (lane < 0) continue;
            double left = X(timeline, run.Start), right = X(timeline, run.End);
            dc.DrawRoundedRectangle(runBrush, null, new Rect(left, RulerHeight + lane * LaneHeight + 10, Math.Max(2, right - left), 6), 3, 3);
        }

        var selected = playback.SelectedStepId;
        var current = playback.CurrentItem;
        var dirty = playback.HasPendingDraft;
        var tail = new SolidColorBrush(Color.FromArgb(77, 0xb7, 0x79, 0x1f));
        tail.Freeze();
        var handle = new SolidColorBrush(Color.FromRgb(0xb7, 0x79, 0x1f));
        handle.Freeze();
        var hatch = HatchBrush();
        var blockText = IsDark ? new SolidColorBrush(Color.FromRgb(0xe5, 0xed, 0xf5)) : new SolidColorBrush(Color.FromRgb(0x1f, 0x23, 0x28));
        blockText.Freeze();
        foreach (var item in timeline.Items)
        {
            var rect = BlockRect(timeline, item);
            var lane = IndexOfLane(timeline, item.LaneId);
            if (item.TimeoutEnd is { } timeoutEnd)
            {
                var tailRect = new Rect(rect.Right, RulerHeight + lane * LaneHeight + 11, Math.Max(0, X(timeline, Math.Min(timeoutEnd, timeline.Total * 2)) - rect.Right), 4);
                dc.DrawRoundedRectangle(tail, null, tailRect, 2, 2);
                dc.DrawRoundedRectangle(handle, null, HandleRect(timeline, item, timeoutEnd), 3, 3);
            }
            if (item.HasDelayHandle) dc.DrawRoundedRectangle(handle, null, HandleRect(timeline, item, item.End), 3, 3);
            var isSelected = item.StepId == selected;
            var border = new Pen(isSelected && dirty ? accent : new SolidColorBrush(Color.FromArgb(31, 15, 23, 42)), 1);
            if (isSelected && dirty) border.DashStyle = DashStyles.Dash;
            dc.DrawRoundedRectangle(KindBrush(item.Kind), border, rect, 4, 4);
            if (item.IsNg) dc.DrawRoundedRectangle(hatch, null, rect, 4, 4);
            if (current is not null && ReferenceEquals(item, current)) dc.DrawRoundedRectangle(null, new Pen(accent, 2), Inflate(rect, 1), 5, 5);
            if (isSelected) dc.DrawRoundedRectangle(null, new Pen(text, 2), Inflate(rect, -1), 4, 4);
            // 이름은 두 글자 이상 보일 때만 쓴다. 한 글자 + "…"("제…", "O…")는 읽을 수 없어 대신 흐름도 카드와 같은 스텝 번호(01)를 쓰고,
            // 번호도 안 들어가면 비운다. 이름은 블록 도움말(#번호 이름 · 시간)로 본다(시각 QA P-06).
            if (rect.Width > 8)
            {
                bool named = BlockLabelFits(item.Name, rect.Width - 8, Text);
                var label = named
                    ? Text(item.Name, 11.5, blockText, rect.Width - 8)
                    : Text((item.Index + 1).ToString("00", CultureInfo.InvariantCulture), 10.5, blockText);
                double labelWidth = label.WidthIncludingTrailingWhitespace;
                // 번호는 블록 가운데에 둔다. 블록이 번호보다 좁으면 쓰지 않는다.
                if (named || labelWidth <= rect.Width - 4)
                    dc.DrawText(label, new Point(named ? rect.Left + 4 : rect.Left + (rect.Width - labelWidth) / 2, rect.Top + (rect.Height - label.Height) / 2));
            }
        }

        // 시안 v24(12차): 고른 블록 오른쪽의 연필. 눌러야 편집 칸이 뜬다(블록을 고르기만 해서는 뜨지 않는다). 재생 중에는 숨긴다.
        _pencilRect = null;
        if (!playback.IsPlaying && selected is not null
            && (timeline.Items.FirstOrDefault(item => item.StepId == selected && !item.IsNg) ?? timeline.Items.FirstOrDefault(item => item.StepId == selected)) is { } chosen)
        {
            var block = BlockRect(timeline, chosen);
            var pencil = new Rect(Math.Min(ActualWidth - 24, block.Right + 4), block.Top + (block.Height - 22) / 2, 22, 22);
            bool OverlapsBlock(Rect bounds) => timeline.Items.Any(item => item.LaneId == chosen.LaneId &&
                item.StepId != chosen.StepId && BlockRect(timeline, item).IntersectsWith(bounds));
            if (OverlapsBlock(pencil))
            {
                var left = new Rect(block.Left - 26, pencil.Top, 22, 22);
                if (left.Left > TrackLeft && !OverlapsBlock(left)) pencil = left;
            }
            _pencilRect = pencil;
            dc.DrawRoundedRectangle(panel, new Pen(accent, 1), pencil, 6, 6);
            // Geometry.Parse 결과는 고정(Frozen) 객체라 Transform을 직접 바꿀 수 없다. 그리기 변환으로 옮기고 줄인다.
            dc.PushTransform(new TranslateTransform(pencil.Left + 4.4, pencil.Top + 4.4));
            dc.PushTransform(new ScaleTransform(0.55, 0.55));
            dc.DrawGeometry(null, new Pen(accent, 1.6 / 0.55) { LineJoin = PenLineJoin.Round }, PencilGlyph);
            dc.Pop();
            dc.Pop();
        }

        // 재생 헤드(빨간 선 + 위 삼각형, 시안 v24)
        var playhead = new SolidColorBrush(Color.FromRgb(0xc0, 0x39, 0x2b));
        playhead.Freeze();
        var px = X(timeline, Math.Min(playback.Time, timeline.Total));
        dc.DrawRectangle(playhead, null, new Rect(px - 1, 0, 2, ActualHeight));
        var triangle = new StreamGeometry();
        using (var g = triangle.Open())
        {
            g.BeginFigure(new Point(px - 6, 0), true, true);
            g.LineTo(new Point(px + 6, 0), true, false);
            g.LineTo(new Point(px, 7), true, false);
        }
        triangle.Freeze();
        dc.DrawGeometry(playhead, null, triangle);

        if (_drag is DragKind.Timeout or DragKind.Delay && _dragItem is not null)
        {
            var tip = Text(_dragSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s", 11, panel);
            var lane = IndexOfLane(timeline, _dragItem.LaneId);
            var at = new Point(X(timeline, _dragItem.Start + _dragSeconds) - tip.Width / 2 - 6, RulerHeight + lane * LaneHeight - tip.Height - 4);
            dc.DrawRoundedRectangle(text, null, new Rect(at.X, at.Y, tip.Width + 12, tip.Height + 2), 4, 4);
            dc.DrawText(tip, new Point(at.X + 6, at.Y + 1));
        }
    }

    private static Rect Inflate(Rect rect, double amount) { rect.Inflate(amount, amount); return rect; }

    // 블록 이름을 그릴지: 이름 전체가 들어가거나, 앞 두 글자 + "…"가 들어가면 그린다(그 사이 폭은 그리기에서 "…"로 줄인다).
    private static bool BlockLabelFits(string name, double available, Func<string, double, Brush, double, FormattedText> text)
    {
        if (available <= 0 || string.IsNullOrWhiteSpace(name)) return false;
        return text(name, 11.5, Brushes.Black, 0).WidthIncludingTrailingWhitespace <= available;
    }

    private Rect HandleRect(SequenceTimeline timeline, SequenceTimelineItem item, double atSeconds)
    {
        var lane = IndexOfLane(timeline, item.LaneId);
        return new Rect(X(timeline, atSeconds) - HandleWidth / 2, RulerHeight + lane * LaneHeight + 4, HandleWidth, LaneHeight - 8);
    }

    private static Brush HatchBrush()
    {
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 8, 8));
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(20, 0, 0, 0)), 4);
            dc.DrawLine(pen, new Point(0, 8), new Point(8, 0));
        }
        var brush = new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }

    private (SequenceTimelineItem Item, DragKind Kind)? HitHandle(SequenceTimeline timeline, Point point)
    {
        foreach (var item in timeline.Items)
        {
            if (item.TimeoutEnd is { } end && Inflate(HandleRect(timeline, item, end), 3).Contains(point)) return (item, DragKind.Timeout);
            if (item.HasDelayHandle && Inflate(HandleRect(timeline, item, item.End), 3).Contains(point)) return (item, DragKind.Delay);
        }
        return null;
    }

    private SequenceTimelineItem? HitBlock(SequenceTimeline timeline, Point point) =>
        timeline.Items.LastOrDefault(item => Inflate(BlockRect(timeline, item), 1).Contains(point));

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Playback is not { } playback || playback.Timeline.IsEmpty) return;
        Focus();
        var point = e.GetPosition(this);
        var timeline = playback.Timeline;
        if (_pencilRect is { } pencil && pencil.Contains(point) && playback.SelectedStepId is { } editId)
        {
            var editItem = timeline.FindItem(editId);
            EditRequested?.Invoke(this, new SequenceStepEditRequest(editId, editItem is null ? pencil : BlockRect(timeline, editItem)));
            e.Handled = true;
            return;
        }
        if (HitHandle(timeline, point) is { } hit)
        {
            _drag = hit.Kind;
            _dragItem = hit.Item;
            _dragSeconds = hit.Kind == DragKind.Timeout ? (hit.Item.TimeoutEnd ?? hit.Item.End) - hit.Item.Start : hit.Item.Duration;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (point.Y < RulerHeight || Math.Abs(point.X - X(timeline, playback.Time)) < 4)
        {
            _drag = DragKind.Scrub;
            CaptureMouse();
            playback.Scrub(Seconds(timeline, point.X), commit: false);
            e.Handled = true;
            return;
        }
        if (HitBlock(timeline, point) is { } item)
        {
            if (e.ClickCount >= 2) EditRequested?.Invoke(this, new SequenceStepEditRequest(item.StepId, BlockRect(timeline, item)));
            else playback.SelectItem(item);
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Playback is not { } playback) return;
        var timeline = playback.Timeline;
        var point = e.GetPosition(this);
        switch (_drag)
        {
            case DragKind.Scrub:
                playback.Scrub(Seconds(timeline, point.X), commit: false);
                return;
            case DragKind.Timeout or DragKind.Delay when _dragItem is not null:
                _dragSeconds = Math.Max(0.5, Math.Round((Seconds(timeline, point.X) - _dragItem.Start) * 2) / 2);
                InvalidateVisual();
                return;
        }
        // 도움말: 블록은 "#08 이름 · 1.00 s", 손잡이는 끄는 방법
        string? key = null;
        object? tip = null;
        if (_pencilRect is { } pencil && pencil.Contains(point))
        {
            key = "pencil";
            tip = OpenVisionLanguageService.T("Seq.EditCard.PencilTip");
            Cursor = Cursors.Hand;
        }
        else if (HitHandle(timeline, point) is { } hit)
        {
            key = "h:" + hit.Item.StepId;
            tip = hit.Kind == DragKind.Timeout
                ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Track.TimeoutTip"), ((hit.Item.TimeoutEnd ?? hit.Item.End) - hit.Item.Start).ToString("0.#", CultureInfo.InvariantCulture))
                : OpenVisionLanguageService.T("Seq.Track.DelayTip");
            Cursor = Cursors.SizeWE;
        }
        else if (HitBlock(timeline, point) is { } item)
        {
            key = "b:" + item.StepId + item.IsNg;
            tip = string.Format(CultureInfo.InvariantCulture, "#{0:00} {1} · {2:0.00} s", item.Index + 1, item.Name, item.Duration);
            Cursor = Cursors.Hand;
        }
        else if (point.X < LabelWidth && point.Y >= RulerHeight && (int)((point.Y - RulerHeight) / LaneHeight) is var laneIndex && laneIndex >= 0 && laneIndex < timeline.Lanes.Count
            && timeline.Lanes[laneIndex].FullName is { Length: > 0 } fullName)
        {
            key = "l:" + timeline.Lanes[laneIndex].Id;
            tip = fullName;
            Cursor = null;
        }
        else Cursor = point.Y < RulerHeight ? Cursors.SizeWE : null;
        if (key != _hoverKey)
        {
            _hoverKey = key;
            ToolTip = tip;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (Playback is not { } playback) { _drag = DragKind.None; return; }
        var kind = _drag;
        var item = _dragItem;
        _drag = DragKind.None;
        _dragItem = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (kind == DragKind.Scrub) playback.Scrub(Seconds(playback.Timeline, e.GetPosition(this).X), commit: true);
        else if (kind == DragKind.Timeout && item is not null) playback.SetDraftTimeout(item.StepId, _dragSeconds);
        else if (kind == DragKind.Delay && item is not null) playback.SetDraftDelay(item.StepId, _dragSeconds);
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag != DragKind.None) { _drag = DragKind.None; _dragItem = null; InvalidateVisual(); }
    }
}

