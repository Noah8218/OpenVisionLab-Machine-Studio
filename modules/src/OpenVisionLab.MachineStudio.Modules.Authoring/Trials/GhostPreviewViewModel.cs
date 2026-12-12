using System.Globalization;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>미리보기 변형으로 움직인 영상 네 모서리와 원래 영상 사각형(0..W, 0..H) 밖으로 나간 양.</summary>
public sealed record GhostPreviewBounds(IReadOnlyList<(double X, double Y)> Corners, double Width, double Height)
{
    private const double Tolerance = 0.001;

    public double MinX => Corners.Min(point => point.X);
    public double MaxX => Corners.Max(point => point.X);
    public double MinY => Corners.Min(point => point.Y);
    public double MaxY => Corners.Max(point => point.Y);
    public double Left => Math.Max(0, -MinX);
    public double Right => Math.Max(0, MaxX - Width);
    public double Top => Math.Max(0, -MinY);
    public double Bottom => Math.Max(0, MaxY - Height);
    public bool Outside => Left > Tolerance || Right > Tolerance || Top > Tolerance || Bottom > Tolerance;
}

/// <summary>시안 niGhostBounds와 같은 식의 순수 함수. 제품 ROI · 카메라 시야 판정이 아니라 영상 사각형 기준의 경계 이탈만 계산한다.</summary>
public static class GhostPreviewGeometry
{
    public static GhostPreviewBounds Bounds(double width, double height, double x, double y, double angleDegrees, double tiltDegrees)
    {
        var angle = angleDegrees * Math.PI / 180;
        var k = Math.Cos(tiltDegrees * Math.PI / 180);
        var c = Math.Cos(angle);
        var s = Math.Sin(angle);
        (double X, double Y)[] corners = [(-width / 2, -height / 2), (width / 2, -height / 2), (width / 2, height / 2), (-width / 2, height / 2)];
        var moved = corners
            .Select(p => (X: width / 2 + x + p.X * c - p.Y * k * s, Y: height / 2 + y + p.X * s + p.Y * k * c))
            .ToArray();
        return new GhostPreviewBounds(moved, width, height);
    }

    /// <summary>경계 안내 한 줄. 잘림 방향은 0.001 px를 넘는 것만 "왼쪽 · 오른쪽 · 위 · 아래" 순으로 쓴다.</summary>
    public static string Describe(GhostPreviewBounds bounds, double x, double y)
    {
        var shiftX = Signed(x);
        var shiftY = Signed(y);
        var sides = new List<string>();
        void Add(string key, double amount)
        {
            if (amount > 0.001)
                sides.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), amount.ToString("F1", CultureInfo.InvariantCulture)));
        }
        Add("Ghost.Preview.Side.Left", bounds.Left);
        Add("Ghost.Preview.Side.Right", bounds.Right);
        Add("Ghost.Preview.Side.Top", bounds.Top);
        Add("Ghost.Preview.Side.Bottom", bounds.Bottom);
        return sides.Count == 0
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.Preview.BoundsInside"), shiftX, shiftY)
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.Preview.BoundsClipped"), string.Join(" / ", sides), shiftX, shiftY);
    }

    private static string Signed(double value) => value.ToString("+0;-0;0", CultureInfo.InvariantCulture);
}

/// <summary>
/// 역할: 촬영·검사의 "장면 겹쳐 보기" 창(Ghost 미적용 영상 변형 미리보기) 상태. 원본 영상은 바꾸지 않고 표시 변환 값 5개만 가진다.
/// 흐름: 창이 슬라이더 값을 바인딩 → 복사 단추가 값과 출처를 복사 처리기(MainViewModel → GhostDraftStore.Add)에 넘기고 성공하면 CloseRequested.
/// </summary>
public sealed class GhostPreviewViewModel : ViewModelBase
{
    private readonly GhostDraftSource _source;
    private readonly Func<GhostDraftSource, GhostDraftValues, bool> _copyHandler;
    private double _x, _y, _angle, _tilt, _gain = 100;

    public GhostPreviewViewModel(BitmapSource image, string sourceName, int pixelWidth, int pixelHeight,
        GhostDraftSource source, Func<GhostDraftSource, GhostDraftValues, bool> copyHandler)
    {
        Image = image;
        SourceName = sourceName;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        _source = source;
        _copyHandler = copyHandler;
        CopyCommand = new RelayCommand(_ => Copy());
    }

    /// <summary>복사에 성공해 창을 닫아야 할 때.</summary>
    public event Action? CloseRequested;

    public BitmapSource Image { get; }
    public string SourceName { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public ICommand CopyCommand { get; }

    public double X { get => _x; set { if (SetProperty(ref _x, Clamp(value, -50, 50))) Changed(nameof(XText)); } }
    public double Y { get => _y; set { if (SetProperty(ref _y, Clamp(value, -50, 50))) Changed(nameof(YText)); } }
    public double Angle { get => _angle; set { if (SetProperty(ref _angle, Clamp(value, -45, 45))) Changed(nameof(AngleText)); } }
    public double Tilt { get => _tilt; set { if (SetProperty(ref _tilt, Clamp(value, -30, 30))) { Changed(nameof(TiltText)); OnPropertyChanged(nameof(TiltScale)); } } }
    public double Gain
    {
        get => _gain;
        set { if (SetProperty(ref _gain, Clamp(value, 50, 150))) { Changed(nameof(GainText)); OnPropertyChanged(nameof(DarkOverlayOpacity)); OnPropertyChanged(nameof(LightOverlayOpacity)); } }
    }

    public string XText => $"{X:0} px";
    public string YText => $"{Y:0} px";
    public string AngleText => $"{Angle:0} °";
    public string TiltText => $"{Tilt:0} °";
    public string GainText => $"{Gain:0} %";

    public string OriginalCaption => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.Preview.OriginalCaption"), SourceName);

    /// <summary>세로 배율. 기울기를 cos로 줄이는 단순 투영이다.</summary>
    public double TiltScale => Math.Cos(Tilt * Math.PI / 180);

    // shortcut: 밝기는 곱셈이 아니라 덧칠로 근사 — 정확한 밝기 곱이 필요하면 픽셀 곱 비트맵으로 바꾼다
    public double DarkOverlayOpacity => Gain < 100 ? 1 - Gain / 100 : 0;
    public double LightOverlayOpacity => Gain > 100 ? Math.Min(0.5, (Gain - 100) / 100 * 0.5) : 0;

    public string BoundsText => GhostPreviewGeometry.Describe(GhostPreviewGeometry.Bounds(PixelWidth, PixelHeight, X, Y, Angle, Tilt), X, Y);

    private void Changed(string textProperty)
    {
        OnPropertyChanged(textProperty);
        OnPropertyChanged(nameof(BoundsText));
    }

    private static double Clamp(double value, double min, double max) => double.IsNaN(value) ? min : Math.Clamp(Math.Round(value), min, max);

    private void Copy()
    {
        if (_copyHandler(_source, new GhostDraftValues(X, Y, Angle, Tilt, Gain))) CloseRequested?.Invoke();
    }
}
