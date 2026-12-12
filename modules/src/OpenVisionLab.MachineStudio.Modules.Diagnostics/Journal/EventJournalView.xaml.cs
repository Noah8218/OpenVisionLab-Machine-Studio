using System.Windows;
using System.Windows.Controls;
using OpenVisionLab.MachineStudio.View.Startup;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

public partial class EventJournalView : UserControl, IJournalView
{
    public static readonly DependencyProperty IsInlineProperty = DependencyProperty.Register(nameof(IsInline), typeof(bool), typeof(EventJournalView), new PropertyMetadata(false));

    public bool IsInline
    {
        get => (bool)GetValue(IsInlineProperty);
        set => SetValue(IsInlineProperty, value);
    }

    private readonly StartupDeferredView _content;

    public EventJournalView()
    {
        // 셸 아래 도크(기본 닫힘)와 결과 작업 공간의 세션 기록 탭은 첫 화면에 보이지 않는다.
        // 앱 시작 중에는 처음 보일 때(또는 첫 화면 뒤 유휴 시간에) 만든다.
        _content = new StartupDeferredView(this, CreateContent);
    }

    private void CreateContent()
    {
        InitializeComponent();
        // 지원 진단 모듈이 없으면 기록 목록이 폭을 다 쓴다.
        if (SupportDiagnosticsSlot.Content is null) SupportDiagnosticsColumn.Width = new GridLength(0);
    }

    /// <summary>화면 안의 요소를 이름으로 찾기 전에 부른다. 아직 만들지 않았으면 지금 만든다.</summary>
    public void EnsureContent() => _content.Ensure();

    /// <summary>내용이 있으면 바로, 없으면 만든 직후에 실행한다(셸이 안쪽 단추에 처리기를 걸 때).</summary>
    public void WhenContentCreated(Action action) => _content.WhenCreated(action);
}
