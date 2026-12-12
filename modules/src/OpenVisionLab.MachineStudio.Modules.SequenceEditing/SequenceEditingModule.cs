using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Project;
using OpenVisionLab.MachineStudio.View.Sequence;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Modules.SequenceEditing;

/// <summary>시퀀스 보기 · 편집 모듈. 없으면 2. 시퀀스 편집 단계와 스텝 목록 · 검사기 · 넣기 창이 없고, 자동 생성한 시퀀스로 실행만 한다.</summary>
public sealed class SequenceEditingModule : IMachineModule
{
    private static bool s_isTemplateDialogOpen;

    public string Id => "openvisionlab.sequenceediting";
    public string DisplayNameKey => "Module.SequenceEditing.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public static ICommand ShowStepTemplateCommand { get; } = new RelayCommand(source =>
    {
        if (source is FrameworkElement element) ShowStepTemplateDialog(element);
    });

    public static ICommand EnterMinimapCommand { get; } = new RelayCommand(owner =>
    {
        if (owner is ShellWindow shell) shell.SequenceMinimap?.Enter();
    });

    internal static void ShowInsertPopup(Window owner, SequenceStepInsertPopupViewModel model)
    {
        var popup = new SequenceStepInsertPopup { Owner = owner, DataContext = model };
        void OnInserted(object? sender, EventArgs args) => popup.Close();
        void ShowCycle()
        {
            popup.Close();
            SequenceCycleDraftDialog.Open(owner, model.Editor);
        }
        void ShowDraft(StepDraftKind kind)
        {
            popup.Close();
            MachineModules.Current.Get<IAuthoringShellModule>()?.OpenStepDraft(kind, owner, model.Editor, model.InsertionAnchor, model.InsertionPath);
        }

        model.Inserted += OnInserted;
        model.CycleDraftRequested += ShowCycle;
        model.DraftRequested += ShowDraft;
        try { popup.ShowDialog(); }
        finally
        {
            model.Inserted -= OnInserted;
            model.CycleDraftRequested -= ShowCycle;
            model.DraftRequested -= ShowDraft;
        }
    }

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<ISequenceEditingShellModule>(new Shell());
        registry.Add<IShellViews>(new Views());
    }

    /// <summary>스텝 종류 대화상자를 연다. source의 DataContext(SequenceEditorViewModel 또는 그 상위)를 넘긴다. 한 번에 하나만 연다.</summary>
    internal static void ShowStepTemplateDialog(FrameworkElement source)
    {
        if (s_isTemplateDialogOpen) return;
        s_isTemplateDialogOpen = true;
        var editor = source.DataContext as SequenceEditorViewModel;
        try
        {
            // This default applies once per dialog. Adding an axis step resets the target for later authoring.
            if (editor is { AxisStepTargetId.Length: 0, CanChooseStepTemplate: true, AxisStepTargets: [var target] })
                editor.AxisStepTargetId = target.Id;
            // 폭 · 높이 상한 · 자리는 대화상자가 소유 창에 맞춘다(SequenceStepTemplateDialog.OnSourceInitialized · OnSizeChanged).
            new SequenceStepTemplateDialog { Owner = Window.GetWindow(source), DataContext = source.DataContext }.ShowDialog();
        }
        finally
        {
            s_isTemplateDialogOpen = false;
            editor?.ClearSignalAnalogDraft();
        }
    }

    private sealed class Views : IShellViews
    {
        public FrameworkElement? CreateView(string slot) => slot switch
        {
            "sequence.inspector" => Inspector("SequenceStepInspector", card: false),
            "sequence.inspector.card" => Inspector("EquipmentStepInspector", card: true),
            "sequence.steplist" => StepList(),
            "sequence.playback" => new SequencePlaybackBarView(),
            "sequence.flow" => Flow(),
            "sequence.workspace" => new SequenceWorkspaceView(),
            _ => null
        };

        // 검사기는 자리의 Tag(MainViewModel)를 MainContext로 받는다. 이름은 자리와 같게 두어 화면 트리에서 찾는 쪽이 그대로 찾는다.
        private static FrameworkElement Inspector(string name, bool card)
        {
            var view = new SequenceStepInspectorView { Name = name };
            if (card) { view.IsInline = true; view.IsEditCard = true; }
            view.SetBinding(SequenceStepInspectorView.MainContextProperty, new Binding("Tag") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ModuleSlot), 1) });
            return view;
        }

        private static FrameworkElement StepList()
        {
            var view = new SequenceStepListView { Name = "SequenceStepListHost" };
            view.SetBinding(SequenceStepListView.IsAttachedModeProperty, new Binding("DataContext.Navigation.IsEquipmentStepList")
            { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(LeftToolRegionView), 1) });
            return view;
        }

        private static FrameworkElement Flow()
        {
            var view = new SequenceEditorView { ShowInlineEditor = false, ShowUnitSettings = false, IsR24Docked = true };
            view.SetBinding(SequenceEditorView.StepViewIndexProperty, new Binding("ProcessViewIndex") { Mode = BindingMode.TwoWay });
            return view;
        }
    }

    private sealed class Shell : ISequenceEditingShellModule
    {
        public ISequenceMinimap CreateMinimap(OpenVisionLab.MachineStudio.View.Shell.ShellWindow shell) => new SequenceMinimapController(shell);
        public void ShowStepTemplateDialog(FrameworkElement source) => SequenceEditingModule.ShowStepTemplateDialog(source);

        public bool ActivateOpenStepInsert() => SequenceStepInsertPopup.ActivateIfOpen();

        public void OpenStepInsert(Window owner, SequenceStepInsertPopupViewModel model)
        {
            if (SequenceStepInsertPopup.ActivateIfOpen()) return;
            ShowInsertPopup(owner, model);
        }

        public void OpenStepInsertPosition(Window owner, StepInsertPositionViewModel model) => new StepInsertPositionDialog(model) { Owner = owner }.ShowDialog();

        public bool OpenStepMenu(Window owner, SequenceStepEditorItem step) => SequenceStepContextMenu.OpenForSelectedStep(owner, step);

        public void ShowStepProperties(Window owner, SequenceEditorViewModel editor, SequenceStepEditorItem step, bool focusName) =>
            SequenceStepContextMenu.ShowProperties(owner, editor, step, focusName);

        public ISequenceEditCard CreateEditCard() => new SequenceStepEditCard();

        // 흐름도는 장면 문서에 남은 편집기이고, 스텝 표는 같은 편집기를 표만 보이게 하나 더 만든다.
        public (FrameworkElement Table, FrameworkElement Tracks) CreateDockParts(FrameworkElement flow, FrameworkElement scene)
        {
            if (flow is SequenceEditorView editor) editor.DockedPart = SequenceEditorDockedPart.Flow;
            var table = new SequenceEditorView { ShowInlineEditor = false, ShowUnitSettings = false, IsR24Docked = true, Name = "SequenceTableEditor" };
            table.SetBinding(FrameworkElement.DataContextProperty, new Binding("DataContext.SequenceEditor") { Source = scene });
            table.DockedPart = SequenceEditorDockedPart.Table;
            var tracks = new SequenceTrackPaneView();
            tracks.SetBinding(FrameworkElement.DataContextProperty, new Binding("DataContext") { Source = scene });
            return (table, tracks);
        }
    }
}
