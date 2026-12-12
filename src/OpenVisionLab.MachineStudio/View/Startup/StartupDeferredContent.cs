using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.View.Startup;

/// <summary>
/// 앱 시작 중 첫 화면에 보이지 않는 무거운 화면 내용을 첫 화면이 그려진 뒤로 미루는 구간.
/// App이 셸을 만들기 직전에 Begin, 첫 화면이 그려지고 유휴가 된 뒤 Complete를 부른다. 그 사이에 TryDefer로 맡긴 생성은
/// Complete가 유휴 우선순위로 하나씩 실행한다(그 전에 화면이 먼저 내용을 만들었으면 맡긴 생성은 아무 것도 하지 않아야 한다).
/// Begin이 없는 경우(시험 · 명령줄)와 Complete 뒤에는 TryDefer가 false를 돌려 호출한 쪽이 바로 만든다. UI 스레드에서만 쓴다.
/// </summary>
internal static class StartupDeferredContent
{
    private static List<Action>? _pending;

    internal static void Begin() => _pending ??= [];

    internal static bool TryDefer(Action create)
    {
        if (_pending is null) return false;
        _pending.Add(create);
        return true;
    }

    internal static void Complete(Dispatcher dispatcher)
    {
        var pending = _pending;
        _pending = null;
        if (pending is null) return;
        foreach (var create in pending)
            dispatcher.BeginInvoke(create, DispatcherPriority.ApplicationIdle);
    }
}

/// <summary>
/// 화면 하나의 내용(InitializeComponent와 그 내용에 거는 연결)을 앱 시작 구간 동안 미루는 문. 화면 생성자에서 만든다.
/// 시작 구간 밖(시험 · 검증 호스트 · 시작 뒤에 만든 화면)이면 생성자 안에서 바로 만들어 예전과 같다.
/// 시작 구간이면 화면이 처음 보일 때, 코드가 <see cref="Ensure"/>를 부를 때, 첫 화면 뒤 유휴 시간(Complete) 중 먼저 오는 때에 한 번 만든다.
/// 만들기 전에는 XAML 이름 필드가 null이다. 화면 안의 요소를 이름으로 찾는 바깥 코드는 먼저 Ensure를 부른다.
/// 미뤄서 만든 화면은 시작 시각표(StartupTimeline)에 "deferred 화면 (계기, 걸린 시간)" 한 줄을 남긴다. UI 스레드에서만 쓴다.
/// </summary>
internal sealed class StartupDeferredView
{
    private readonly FrameworkElement _owner;
    private Action? _create;
    private List<Action>? _whenCreated;

    internal StartupDeferredView(FrameworkElement owner, Action create)
    {
        _owner = owner;
        _create = create;
        if (StartupDeferredContent.TryDefer(() => Create("idle"))) owner.IsVisibleChanged += OnOwnerIsVisibleChanged;
        else Create(null);
    }

    internal bool IsCreated => _create is null;

    /// <summary>내용을 아직 만들지 않았으면 지금 만든다.</summary>
    internal void Ensure() => Create("code");

    /// <summary>내용이 있으면 바로, 없으면 만든 직후에 실행한다(내용 안 요소에 처리기를 거는 바깥 코드용).</summary>
    internal void WhenCreated(Action action)
    {
        if (IsCreated) action();
        else (_whenCreated ??= []).Add(action);
    }

    private void OnOwnerIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) Create("visible");
    }

    private void Create(string? trigger)
    {
        if (_create is not { } create) return;
        _create = null;
        _owner.IsVisibleChanged -= OnOwnerIsVisibleChanged;
        var started = Stopwatch.GetTimestamp();
        // 미루면 부모 XAML의 x:Name이 먼저 붙는다. 화면 XAML 뿌리의 x:Name(예: EventJournalView의 JournalView)이 그 Name을 덮어쓰지 않게 되돌린다.
        var name = _owner.Name;
        create();
        if (name.Length > 0 && _owner.Name != name) _owner.Name = name;
        if (_whenCreated is { } actions)
        {
            _whenCreated = null;
            foreach (var action in actions) action();
        }
        if (trigger is not null)
            StartupTimeline.Mark(string.Create(CultureInfo.InvariantCulture,
                $"deferred {_owner.GetType().Name} ({trigger}, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms)"));
    }
}
