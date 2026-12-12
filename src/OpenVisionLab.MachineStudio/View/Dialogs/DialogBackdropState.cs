using System.Windows.Interop;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: UI 스레드에 모달 창이 하나라도 열려 있는지 알려 준다(0/1 불리언, 개수는 없다).
/// 흐름: WPF 모달 루프가 ComponentDispatcher로 진입 · 종료를 직접 알리므로 ShowDialog 호출부(약 30곳)는 건드리지 않는다.
/// Changed는 첫 모달이 열릴 때(0→1)와 마지막 모달이 닫힐 때(1→0)에만 발생하고, 중첩 모달은 발생시키지 않는다.
/// 네이티브 파일 대화상자 · MessageBox도 모달이면 포함된다.
/// </summary>
public static class DialogBackdropState
{
    // ComponentDispatcher 이벤트는 스레드별이므로 UI 스레드(ShellWindow 생성자 등)에서 처음 접근해야 구독이 UI 스레드에 걸린다.
    // 사전 확인: Enter는 모달이 처음 열릴 때 1번, Leave는 마지막이 닫힌 뒤 1번 발생하고 그 시점의 IsThreadModal은 각각 True/False다.
    static DialogBackdropState()
    {
        ComponentDispatcher.EnterThreadModal += (_, _) => Changed?.Invoke(null, EventArgs.Empty);
        ComponentDispatcher.LeaveThreadModal += (_, _) => Changed?.Invoke(null, EventArgs.Empty);
    }

    public static bool IsOpen => ComponentDispatcher.IsThreadModal;

    private static bool _devSpecOpen;

    /// <summary>개발 명세서(도움말) 창이 열려 있는 동안 true. 그 창은 모달이 아니라 IsOpen에 안 잡히므로 창이 직접 켜고 끈다. 셸은 이때 시안 #r66DevSpecModal 덮개(Ovl.DevSpec.Backdrop)를 흐림 없이 깐다.</summary>
    public static bool DevSpecOpen
    {
        get => _devSpecOpen;
        set
        {
            if (_devSpecOpen == value) return;
            _devSpecOpen = value;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }

    public static event EventHandler? Changed;
}
