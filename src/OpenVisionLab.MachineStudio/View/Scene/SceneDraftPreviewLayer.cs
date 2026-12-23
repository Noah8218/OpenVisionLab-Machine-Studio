using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 시안 v24 E15: 1. 장비 배치에서 속성 칸을 고쳤지만 아직 [변경 적용] 전이면, 장면에 그 초안 모양을 청록 점선으로 겹쳐 그리고 "적용 전"을 단다.
/// 적용된 장치 그림은 그대로 두고 이 층만 그린다(누르기는 받지 않음). 초안 값은 장비 속성 편집기(LayoutComponentEditorViewModel)에서 읽기만 한다.
/// 위치 칸의 좌표 기준(유닛 · 축 기준일 수 있음)과 장면 좌표가 다를 수 있어, 초안이 없을 때 읽어 둔 값과의 차이만큼 현재 장면 위치에서 옮겨 그린다.
/// 그리는 장면은 보이는 쪽(3D 미리보기 또는 평면 장면)의 투영을 쓴다. 초안이 있는 동안만(ApplicationIdle 우선순위) 120 ms마다 시점 · 값 변화를 확인한다.
/// </summary>
public sealed partial class SceneDraftPreviewLayer : System.Windows.Controls.Canvas
{
    public static readonly DependencyProperty Scene3DProperty = DependencyProperty.Register(nameof(Scene3D), typeof(MachineScene3DViewport), typeof(SceneDraftPreviewLayer));
    public static readonly DependencyProperty Scene2DProperty = DependencyProperty.Register(nameof(Scene2D), typeof(MachineSceneViewport), typeof(SceneDraftPreviewLayer));

    private readonly DispatcherTimer _timer;
    private string _signature = string.Empty;
    private object? _baselineEditor;
    private string? _baselineItemId;
    private string[] _baseline = [];

    public SceneDraftPreviewLayer()
    {

        // 시점(3D 회전 · 확대) 변화는 알림이 없어 확인 타이머를 쓴다. 다만 Render 우선순위로 늘 돌면 UI 스레드가 ApplicationIdle에
        // 닿지 못하는 일이 있었다(전체 실행 멈춤 진단 2026-12-04: 켜진 타이머가 이 층 하나, ApplicationIdle 대기만 끝나지 않음).
        // 그래서 1. 장비 배치에서 고른 장치에 미적용 초안이 있을 때만 켜고, 우선순위는 ApplicationIdle로 둔다.
        _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => UpdateTimer();
        Unloaded += (_, _) => { _timer.Stop(); UpdateStopEmphasis(null); Hook(null); };
        Loaded += (_, _) => { Hook(DataContext as MainViewModel); UpdateTimer(); };
        DataContextChanged += (_, args) => { Hook(args.NewValue as MainViewModel); UpdateTimer(); };
        // 초안 윤곽 강조색(Ovl.cta-bg)을 OnRender에서 읽으므로 테마 모드 · 색상 팔레트가 바뀌면 다시 그린다.
        Common.AppearanceRedraw.Attach(this);
    }

    private MainViewModel? _hookedMain;
    private System.ComponentModel.INotifyPropertyChanged? _hookedEditor;
    private bool _timerUpdateQueued;

    private void Hook(MainViewModel? main)
    {
        if (_hookedMain is not null)
        {
            _hookedMain.Navigation.PropertyChanged -= OnWatchedPropertyChanged;
            _hookedMain.Layout.PropertyChanged -= OnWatchedPropertyChanged;
        }
        if (_hookedEditor is not null) _hookedEditor.PropertyChanged -= OnWatchedPropertyChanged;
        _hookedEditor = null;
        _hookedMain = main;
        if (main is null) return;
        main.Navigation.PropertyChanged += OnWatchedPropertyChanged;
        main.Layout.PropertyChanged += OnWatchedPropertyChanged;
    }

    private void OnWatchedPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_timerUpdateQueued) return;
        _timerUpdateQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { _timerUpdateQueued = false; UpdateTimer(); });
    }

    /// <summary>타이머는 장비 배치에서 고른 장치에 미적용 초안(배치 · 설정)이 있을 때만 돈다. 초안이 없어지면 한 번 다시 그려 점선을 지운다.</summary>
    private void UpdateTimer()
    {
        var main = DataContext as MainViewModel;
        var editor = main?.Layout.SelectedComponentEditor;
        if (!ReferenceEquals(editor, _hookedEditor))
        {
            if (_hookedEditor is not null) _hookedEditor.PropertyChanged -= OnWatchedPropertyChanged;
            _hookedEditor = editor;
            if (_hookedEditor is not null && IsLoaded) _hookedEditor.PropertyChanged += OnWatchedPropertyChanged;
        }
        var needed = IsLoaded && IsVisible && main is not null &&
            (main.Layout.ConveyorLinks.Count > 0 || main.Layout.AlarmDeviceId is not null ||
             main.Navigation.IsEquipmentWorkspace && !main.IsRunning && (main.Layout.IsHintDragging ||
             editor is not null && (editor.HasPendingPlacementDraft || editor.HasPendingSettingsDraft)));
        if (needed) { if (!_timer.IsEnabled) _timer.Start(); }
        else if (_timer.IsEnabled) _timer.Stop();
        Refresh();
    }

    public MachineScene3DViewport? Scene3D { get => (MachineScene3DViewport?)GetValue(Scene3DProperty); set => SetValue(Scene3DProperty, value); }

    public MachineSceneViewport? Scene2D { get => (MachineSceneViewport?)GetValue(Scene2DProperty); set => SetValue(Scene2DProperty, value); }

    /// <summary>시험용: 지금 그리는 초안이 있는지(장치 외곽 또는 카메라 시야).</summary>
    internal bool HasPreview { get; private set; }

    private void Refresh()
    {
        var preview = BuildPreview();
        var flowKey = UpdateFlow();
        PositionStopActions();
        var signature = preview is null && flowKey.Length == 0 ? string.Empty : preview?.Key + "|" + flowKey + "|" + ProjectionKey();
        if (signature == _signature) return;
        _signature = signature;
        InvalidateVisual();
    }

    private readonly record struct DraftPreview(string Key, Point3[]? Box, double BoxTop, Point3[]? Fov, Point3 LabelAt);

    private readonly record struct Point3(double X, double Y, double Z);

    private DraftPreview? BuildPreview()
    {
        if (DataContext is not MainViewModel main || !main.Navigation.IsEquipmentWorkspace || main.IsRunning) return null;
        var layout = main.Layout;
        if (layout.BeltPreview is { } placement)
        {
            Point3[] Area(double centerY, double width, double depth, double z) =>
            [
                new(placement.X - width / 2, centerY - depth / 2, z),
                new(placement.X + width / 2, centerY - depth / 2, z),
                new(placement.X + width / 2, centerY + depth / 2, z),
                new(placement.X - width / 2, centerY + depth / 2, z)
            ];
            return new DraftPreview(placement.ToString(),
                Area(placement.Y, placement.Width, placement.Depth, placement.Bottom), placement.Top,
                Area(placement.CenterY, placement.FieldWidth, placement.FieldDepth, 81.5),
                new Point3(placement.X, placement.Y, placement.Top));
        }
        if (layout.SelectedComponentEditor is not { } editor || layout.SelectedItem is not { } item || layout.SelectionCount != 1) { _baselineEditor = null; return null; }
        string[] current = [editor.DraftXText, editor.DraftDepthText, editor.DraftBaseElevationText, editor.DraftFootprintWidthText,
            editor.DraftFootprintDepthText, editor.DraftVerticalHeightText, editor.DraftRotationText];
        // 초안이 없을 때의 칸 값을 기준으로 둔다. 다른 장치를 고르거나 초안이 비면 다시 읽는다.
        if (!ReferenceEquals(_baselineEditor, editor) || _baselineItemId != item.Id || !editor.HasPendingPlacementDraft)
        {
            _baselineEditor = editor;
            _baselineItemId = item.Id;
            _baseline = current;
        }
        double Delta(int index) => Parse(current[index]) is { } now && Parse(_baseline[index]) is { } was ? now - was : 0;
        var dx = Delta(0); var dy = Delta(1); var dz = Delta(2); var dw = Delta(3); var dd = Delta(4); var dh = Delta(5); var dr = Delta(6);
        var moved = Math.Abs(dx) + Math.Abs(dy) + Math.Abs(dz) + Math.Abs(dw) + Math.Abs(dd) + Math.Abs(dh) + Math.Abs(dr) > 1e-6;

        Point3[]? fov = null;
        var fovKey = string.Empty;
        if (item.Kind == LayoutItemKind.Camera)
        {
            var fields = editor.SettingsFields.ToArray();
            var fovWidth = fields.FirstOrDefault(field => field.Id == "fovW");
            var fovHeight = fields.FirstOrDefault(field => field.Id == "fovH");
            var widthNow = fovWidth is null ? null : Parse(fovWidth.Value);
            var heightNow = fovHeight is null ? null : Parse(fovHeight.Value);
            var widthWas = fovWidth is null ? null : Parse(fovWidth.Baseline);
            var heightWas = fovHeight is null ? null : Parse(fovHeight.Baseline);
            var sizeChanged = widthNow is { } w1 && widthWas is { } w0 && Math.Abs(w1 - w0) > 1e-6 || heightNow is { } h1 && heightWas is { } h0 && Math.Abs(h1 - h0) > 1e-6;
            if ((sizeChanged || moved) && widthNow is { } fw && heightNow is { } fh && fw > 0 && fh > 0)
            {
                var device = item.CurrentBehaviorBindingId is { } bindingId ? main.CurrentProject?.Devices.FirstOrDefault(entry => entry.Id == bindingId) : null;
                var centerX = item.CurrentX + dx;
                var centerY = (device?.Camera?.Geometry?.CenterY ?? item.CurrentY) + dy;
                var z = IsOverConveyor(layout.Items, centerX, centerY) ? 81.5 : 1.5;
                fov = [new(centerX - fw / 2, centerY - fh / 2, z), new(centerX + fw / 2, centerY - fh / 2, z), new(centerX + fw / 2, centerY + fh / 2, z), new(centerX - fw / 2, centerY + fh / 2, z)];
                fovKey = FormattableString.Invariant($"{centerX:0.##},{centerY:0.##},{fw:0.##},{fh:0.##}");
            }
        }

        Point3[]? box = null;
        double boxTop = 0;
        if (moved)
        {
            var x = item.CurrentX + dx; var y = item.CurrentY + dy;
            var width = Math.Max(1, item.CurrentWidth + dw); var depth = Math.Max(1, item.CurrentHeight + dd);
            var bottom = item.CurrentVerticalBaseElevation + dz; boxTop = bottom + Math.Max(1, item.CurrentVerticalHeight + dh);
            var angle = (item.CurrentRotationDegrees + dr) * Math.PI / 180;
            var (cos, sin) = (Math.Cos(angle), Math.Sin(angle));
            Point3 Corner(double u, double v) => new(x + u * cos - v * sin, y + u * sin + v * cos, bottom);
            box = [Corner(-width / 2, -depth / 2), Corner(width / 2, -depth / 2), Corner(width / 2, depth / 2), Corner(-width / 2, depth / 2)];
        }
        Point3 label;
        if (box is not null)
            label = new Point3(box.Average(point => point.X), box.Average(point => point.Y), boxTop);
        else if (fov is not null)
            label = new Point3(fov.Average(point => point.X), fov.Min(point => point.Y), fov[0].Z);
        else return null;
        var key = string.Join(";", current) + "|" + fovKey + "|" + item.Id;
        return new DraftPreview(key, box, boxTop, fov, label);
    }

    private static bool IsOverConveyor(IEnumerable<LayoutItem> items, double x, double y) =>
        items.Any(part => part.Kind == LayoutItemKind.Conveyor
            && Math.Abs(x - part.CurrentX) <= part.CurrentWidth / 2 && Math.Abs(y - part.CurrentY) <= part.CurrentHeight / 2);

    private static double? Parse(string? text) =>
        double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private string ProjectionKey()
    {
        if (Project(0, 0, 0) is not { } origin || Project(100, 100, 100) is not { } far) return string.Empty;
        return FormattableString.Invariant($"{origin.X:0.#},{origin.Y:0.#},{far.X:0.#},{far.Y:0.#},{ActualWidth:0},{ActualHeight:0}");
    }

    private Point? Project(double x, double y, double z)
    {
        if (Scene3D is { IsVisible: true, ActualWidth: > 2 } scene3D && scene3D.ProjectToScreen(x, y, z) is { } point3D)
            return scene3D.TranslatePoint(point3D, this);
        if (Scene2D is { IsVisible: true, ActualWidth: > 2 } scene2D && scene2D.CurrentViewProjection is { } projection)
            return scene2D.TranslatePoint(projection.ToScreen(x, y, z), this);
        return null;
    }

    protected override void OnRender(DrawingContext context)
    {
        HasPreview = false;
        DrawFlow(context);
        if (BuildPreview() is not { } preview) return;
        var accent = TryFindResource("Ovl.cta-bg") as Brush ?? new SolidColorBrush(Color.FromRgb(0x0F, 0x76, 0x6E));
        var pen = new Pen(accent, 1.6) { DashStyle = new DashStyle([4, 3], 0) };
        pen.Freeze();
        var drew = false;
        if (preview.Box is { } box)
        {
            var bottom = box.Select(point => Project(point.X, point.Y, point.Z)).ToArray();
            var top = box.Select(point => Project(point.X, point.Y, preview.BoxTop)).ToArray();
            if (bottom.All(point => point is not null) && top.All(point => point is not null))
            {
                for (int index = 0; index < 4; index++)
                {
                    var next = (index + 1) % 4;
                    context.DrawLine(pen, bottom[index]!.Value, bottom[next]!.Value);
                    context.DrawLine(pen, top[index]!.Value, top[next]!.Value);
                    context.DrawLine(pen, bottom[index]!.Value, top[index]!.Value);
                }
                drew = true;
            }
        }
        if (preview.Fov is { } fov)
        {
            var points = fov.Select(point => Project(point.X, point.Y, point.Z)).ToArray();
            if (points.All(point => point is not null))
            {
                for (int index = 0; index < 4; index++) context.DrawLine(pen, points[index]!.Value, points[(index + 1) % 4]!.Value);
                drew = true;
            }
        }
        if (!drew || Project(preview.LabelAt.X, preview.LabelAt.Y, preview.LabelAt.Z) is not { } anchor) return;
        HasPreview = true;
        var text = new FormattedText(OpenVisionLanguageService.T("V26D.DraftPreview"), CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Common.ThemeTypeface.Get(this, "Ovl.FontWeight.Strong"), 11, accent, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var rect = new Rect(anchor.X - text.Width / 2 - 5, anchor.Y - text.Height - 8, text.Width + 10, text.Height + 3);
        var panel = TryFindResource("Ovl.panel") as Brush ?? Brushes.White;
        context.DrawRoundedRectangle(panel, new Pen(accent, 1), rect, 3, 3);
        context.DrawText(text, new Point(rect.X + 5, rect.Y + 1.5));
    }
}
