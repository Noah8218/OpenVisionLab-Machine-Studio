using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>역할: 시안이 시작 화면 첫 사용 띠의 둘째 문장을 지우는 창(02 · 07: 첫 2D 연동 체험 안내, 복구 파일 열기)이 열려 있는지 알린다.</summary>
public static class StartBandHint
{
    private static int _count;

    public static bool IsActive => _count > 0;

    public static event EventHandler? Changed;

    public static void Track(Window window)
    {
        bool loaded = false;
        window.Loaded += (_, _) =>
        {
            if (loaded) return;
            loaded = true;
            _count++;
            Changed?.Invoke(null, EventArgs.Empty);
        };
        window.Closed += (_, _) =>
        {
            if (!loaded) return;
            loaded = false;
            if (_count > 0) _count--;
            Changed?.Invoke(null, EventArgs.Empty);
        };
    }
}
