namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>
/// 뷰가 정적 이벤트(언어 변경, 라이브러리 끌기)를 구독할 때 이벤트에 거는 전달자. 뷰는 약한 참조로만 가리킨다.
/// </summary>
/// <remarks>
/// 정적 이벤트에 뷰의 메서드를 바로 걸면 구독이 남아 있는 동안 뷰와 그 위의 셸 · MainViewModel이 수거되지 않는다.
/// 도킹 칸(DockPaneSlot)에 붙는 뷰는 논리 부모(DockWorkspaceHost)와 시각 부모가 달라 Unloaded가 오지 않거나
/// Loaded가 Unloaded 없이 두 번 온다(2026-12-05 숨은 셸 20회 생성 · 해제 측정에서 닫은 셸 20개가 모두 남음).
/// 그래서 Loaded/Unloaded 짝에만 기대지 않는다: <see cref="Attach"/>는 여러 번 불러도 한 번만 걸고,
/// 뷰가 수거된 뒤에는 전달자가 다음 알림 때 스스로 구독을 푼다. 전달할 처리(forward)는 뷰를 붙잡지 않도록 static 람다로 넘긴다.
/// UI 스레드에서 Attach/Detach를 부르는 것을 전제로 한다.
/// </remarks>
internal sealed class WeakStaticEventLease
{
    private readonly Action _add;
    private readonly Action _remove;
    private bool _attached;

    private WeakStaticEventLease(Action add, Action remove)
    {
        _add = add;
        _remove = remove;
    }

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _add();
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _remove();
    }

    internal static WeakStaticEventLease Create<TView>(TView view, Action<EventHandler> add, Action<EventHandler> remove, Action<TView, object?, EventArgs> forward)
        where TView : class
    {
        var target = new WeakReference<TView>(view);
        WeakStaticEventLease? lease = null;
        EventHandler handler = (sender, args) =>
        {
            if (target.TryGetTarget(out var alive)) forward(alive, sender, args);
            else lease?.Detach();
        };
        return lease = new WeakStaticEventLease(() => add(handler), () => remove(handler));
    }

    internal static WeakStaticEventLease Create<TView, T>(TView view, Action<Action<T>> add, Action<Action<T>> remove, Action<TView, T> forward)
        where TView : class
    {
        var target = new WeakReference<TView>(view);
        WeakStaticEventLease? lease = null;
        Action<T> handler = value =>
        {
            if (target.TryGetTarget(out var alive)) forward(alive, value);
            else lease?.Detach();
        };
        return lease = new WeakStaticEventLease(() => add(handler), () => remove(handler));
    }

    internal static WeakStaticEventLease Create<TView, T1, T2>(TView view, Action<Action<T1, T2>> add, Action<Action<T1, T2>> remove, Action<TView, T1, T2> forward)
        where TView : class
    {
        var target = new WeakReference<TView>(view);
        WeakStaticEventLease? lease = null;
        Action<T1, T2> handler = (first, second) =>
        {
            if (target.TryGetTarget(out var alive)) forward(alive, first, second);
            else lease?.Detach();
        };
        return lease = new WeakStaticEventLease(() => add(handler), () => remove(handler));
    }
}
