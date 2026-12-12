namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>로봇 팔 경로 위의 점(시안 x = 레이아웃 X, 시안 z = 레이아웃 Y).</summary>
internal readonly record struct ArmPoint(double X, double Y);

/// <summary>겹침을 피하는 카메라 이동 제안: IsX면 머리 X를, 아니면 머리 Y를 From에서 Value로 옮긴다.</summary>
internal readonly record struct ArmFix(bool IsX, double Value, double From);

/// <summary>단추를 누르면 화면 밖으로 전달하는 요청(카메라 id · 이름과 이동 값).</summary>
internal sealed record Scene3DArmFixRequest(string CameraId, string CameraName, bool IsX, double From, double Value);

/// <summary>
/// 역할: 로봇 팔 경로와 고정 카메라 기둥의 겹침 판정과 겹치지 않는 자리 찾기(시안 armHit · armFix를 옮긴 순수 계산).
/// 경로는 선분당 12등분 표본으로 보고, 기둥 상자는 X ±15 · 기둥~머리 Y ±11의 열린 구간이다.
/// </summary>
internal static class CameraArmOverlap
{
    // shortcut: 시안과 같은 표본 12등분 · 상자 15 x 11이라 가는 선분이 상자 모서리를 스치면 놓칠 수 있다. 시안 규칙이 바뀌면 그때 해석 계산으로 바꾼다.
    private const int Samples = 12;
    private const double HalfX = 15, HalfY = 11;
    private const int MaxDistance = 400;
    private const double MaxAbsX = 5000, MaxAbsY = 1000;

    /// <summary>머리 Y에 대한 기둥 Y(Scene3DModel.AddCamera의 poleY와 같은 규칙: 머리가 0 이상이면 +95, 아니면 -95).</summary>
    public static double PostY(double headY) => headY + (headY >= 0 ? 95 : -95);

    public static bool Hits(IReadOnlyList<ArmPoint> path, double headX, double headY)
    {
        var post = PostY(headY);
        double low = Math.Min(post, headY) - HalfY, high = Math.Max(post, headY) + HalfY;
        for (var index = 0; index + 1 < path.Count; index++)
        {
            var (from, to) = (path[index], path[index + 1]);
            for (var step = 0; step <= Samples; step++)
            {
                var x = from.X + (to.X - from.X) * step / Samples;
                var y = from.Y + (to.Y - from.Y) * step / Samples;
                if (x > headX - HalfX && x < headX + HalfX && y > low && y < high) return true;
            }
        }

        return false;
    }

    // 시안 Math.round와 같게(음수 .5도 위로) 0.1 단위로 맞춘다.
    private static double RoundTenth(double value) => Math.Floor(value * 10 + 0.5) / 10;

    /// <summary>겹치지 않는 가장 가까운 자리: 거리 1~400 mm를 차례로 (Y-, Y+, X-, X+) 방향으로 본다. 못 찾으면 null.</summary>
    public static ArmFix? FindFix(IReadOnlyList<ArmPoint> path, double headX, double headY)
    {
        for (var distance = 1; distance <= MaxDistance; distance++)
        {
            for (var direction = 0; direction < 4; direction++)
            {
                var isX = direction >= 2;
                var sign = direction % 2 == 0 ? -1 : 1;
                var nx = RoundTenth(isX ? headX + sign * distance : headX);
                var ny = RoundTenth(isX ? headY : headY + sign * distance);
                if (Math.Abs(nx) > MaxAbsX || Math.Abs(ny) > MaxAbsY) continue;
                if (!Hits(path, nx, ny)) return new ArmFix(isX, isX ? nx : ny, isX ? headX : headY);
            }
        }

        return null;
    }
}
