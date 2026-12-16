using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: [장비·공정] 메뉴의 유닛 청사진 · 바닥 구역 항목이 여는 창을 띄우는 곳. 열 수 없는 상태(편집 잠금 · 유닛 없음)면
/// 창 대신 원인과 조치를 토스트로 띄운다. 창 결과의 반영은 각 창의 뷰모델과 UnitBlueprintWorkflow가 한다.
/// </summary>
internal static class UnitBlueprintDialogHost
{
    public static void OpenClone(MainViewModel main, UnitBlueprintWorkflow workflow, Window? owner)
    {
        if (workflow.EditBlockedReason is { } blocked) { main.ShowToast(blocked); return; }
        if (!main.TryResolvePendingPlacementDraft()) return;
        if (workflow.CurrentUnit is not { } unit) { main.ShowToast(workflow.NoUnitReason); return; }
        UnitBlueprintCloneDialog.Open(owner, new UnitBlueprintCloneDialogViewModel(workflow, workflow.Project, unit.Id, null));
    }

    public static void OpenTemplate(MainViewModel main, UnitBlueprintWorkflow workflow, Window? owner)
    {
        if (workflow.EditBlockedReason is { } blocked) { main.ShowToast(blocked); return; }
        if (!main.TryResolvePendingPlacementDraft()) return;
        UnitBlueprintCloneDialog.Open(owner, new UnitBlueprintCloneDialogViewModel(workflow));
    }

    public static void OpenLibrary(MainViewModel main, UnitBlueprintWorkflow workflow, Window? owner)
    {
        if (!workflow.Store.TryRead(out var entries))
        {
            main.ShowToast(OpenVisionLanguageService.T("ProcessLibrary.Unreadable"));
            return;
        }
        var library = UnitBlueprintLibraryDialog.Open(owner, entries);
        if (library.Selected is not { } entry) return;
        if (workflow.EditBlockedReason is { } blocked) { main.ShowToast(blocked); return; }
        if (!main.TryResolvePendingPlacementDraft()) return;
        if (UnitBlueprintLibraryStore.LoadProject(entry) is not { } source
            || source.Stations.SelectMany(station => station.Units).FirstOrDefault() is not { } unit)
        {
            main.ShowToast(OpenVisionLanguageService.Tr("보관 청사진을 읽지 못했습니다. 청사진 파일이 손상되었을 수 있으니 현재 유닛을 다시 보관하세요."));
            return;
        }
        UnitBlueprintCloneDialog.Open(owner, new UnitBlueprintCloneDialogViewModel(workflow, source, unit.Id, entry.ExternalIds, entry.ExternalTargets));
    }

    public static void OpenFloorZone(MainViewModel main, UnitBlueprintWorkflow workflow, Window? owner)
    {
        if (workflow.EditBlockedReason is { } blocked) { main.ShowToast(blocked); return; }
        FloorZoneDialog.Open(owner, new FloorZoneDialogViewModel(workflow));
    }
}
