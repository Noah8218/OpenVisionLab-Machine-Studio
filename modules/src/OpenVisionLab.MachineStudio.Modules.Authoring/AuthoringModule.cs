using System.Windows;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Diagnostics;
using OpenVisionLab.MachineStudio.View.Simulation;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.Authoring;

/// <summary>작성 도구 모듈. 없으면 유닛 청사진, 바닥 구역, 레이어, 스텝 묶음, 연결 초안, 클릭 기록, 겹쳐 보기, 임시 조건 화면과 메뉴가 없다.</summary>
public sealed class AuthoringModule : IMachineModule
{
    public string Id => "openvisionlab.authoring";
    public string DisplayNameKey => "Module.Authoring.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IAuthoringShellModule>(new Shell());
        registry.Add<IShellViews>(new Views());
    }

    private sealed class Views : IShellViews
    {
        public FrameworkElement? CreateView(string slot) => slot switch
        {
            "experiment.ghost" => new GhostDraftView(),
            "dock.recorder" => new SequenceClickRecorderBarView(),
            _ => null
        };
    }

    private sealed class Shell : IAuthoringShellModule
    {
        public IAuthoringTools Create(MainViewModel main) => new AuthoringTools(main);

        public void OpenStepDraft(StepDraftKind kind, Window? owner, SequenceEditorViewModel editor, SequenceStepEditorItem? anchor, SequenceInsertBranchPath path)
        {
            if (kind == StepDraftKind.BlockTemplate) SequenceBlockTemplateDialog.Open(owner, editor, anchor: anchor, path: path);
            else SequenceSensorCommandDraftDialog.Open(owner, editor, anchor: anchor, path: path);
        }
    }
}
