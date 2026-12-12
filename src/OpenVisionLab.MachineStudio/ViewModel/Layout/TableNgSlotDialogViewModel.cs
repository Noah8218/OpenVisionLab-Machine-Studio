using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>칸 단추 한 개: 글자 · 칸 번호 · 추천 여부(추천 칸은 강조 · 기본 단추).</summary>
internal sealed record TableNgSlotButton(string Text, int Index, bool IsRecommended);

/// <summary>
/// 역할: "회전 테이블 NG 배출 칸 고르기" 창의 문구 · 단추 목록과 고른 결과(Choice).
/// 흐름: 단추 명령이 Choice를 정하고 CloseRequested를 낸다. 창을 그냥 닫으면 Choice는 Closed 그대로다. 프로젝트는 고치지 않고 TableNgSlots.Resolve가 결과를 반영한다.
/// 연관 클래스: TableNgSlots(칸 계산), TableNgSlotDialog(표시).
/// </summary>
internal sealed class TableNgSlotDialogViewModel
{
    internal TableNgSlotDialogViewModel(TableNgSlotInfo info, bool isRepick)
    {
        var free = info.Slots.Where(slot => slot.IsFree).OrderBy(slot => slot.Index).ToList();
        string summary = string.Join(" · ", TableNgSlots.OccupiedSummary(info));
        Title = OpenVisionLanguageService.T("S1K.Ng.Title");
        // 시안 c3TblAsk(R5B3 · R5ZP3): 빈 칸이 하나이거나 없으면 다시 고르기에서도 그 사실을 쓴다. "옮기고" 문장은 옮길 NG 배출 위치가 있을 때만 쓴다(없으면 처음 고르기와 같은 문장).
        Body = free.Count == 0 ? Format("S1K.Ng.BodyNone", summary)
            : free.Count == 1 ? Format("S1K.Ng.BodyOne", free[0].Index, summary)
            : isRepick && info.HasNgExit ? OpenVisionLanguageService.T("S1K.Ng.BodyRepick")
            : Format("S1K.Ng.BodyPick", summary);
        Slots = free.Select(slot => new TableNgSlotButton(TableNgSlots.SlotButtonText(slot), slot.Index, slot.IsRecommended)).ToArray();
        ShowNoPath = !info.HasNgExit;
        ShowDouble = free.Count == 0 && info.StationCount * 2 <= TableNgSlots.MaxStationCount;
        PickCommand = new RelayCommand(parameter => Choose(new(TableNgSlotChoiceKind.Slot, parameter is int index ? index : -1)));
        NoPathCommand = new RelayCommand(_ => Choose(new(TableNgSlotChoiceKind.NoNgPath)));
        DoubleCommand = new RelayCommand(_ => Choose(new(TableNgSlotChoiceKind.DoubleSlots)));
    }

    public string Title { get; }
    public string Body { get; }
    public IReadOnlyList<TableNgSlotButton> Slots { get; }
    public bool ShowNoPath { get; }
    public bool ShowDouble { get; }
    public string NoPathText => OpenVisionLanguageService.T("S1K.Ng.NoPath");
    public string DoubleText => OpenVisionLanguageService.T("S1K.Ng.Double");
    public ICommand PickCommand { get; }
    public ICommand NoPathCommand { get; }
    public ICommand DoubleCommand { get; }

    internal TableNgSlotChoice Choice { get; private set; } = new(TableNgSlotChoiceKind.Closed);

    /// <summary>창을 닫아 달라는 요청. 창(View)이 구독한다.</summary>
    internal event Action? CloseRequested;

    private void Choose(TableNgSlotChoice choice)
    {
        Choice = choice;
        CloseRequested?.Invoke();
    }

    private static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), arguments);
}
