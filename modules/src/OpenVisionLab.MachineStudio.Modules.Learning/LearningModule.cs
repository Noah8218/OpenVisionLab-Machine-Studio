using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Modules.Learning.Gallery;
using OpenVisionLab.MachineStudio.Modules.Learning.Help;
using OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

namespace OpenVisionLab.MachineStudio.Modules.Learning;

/// <summary>
/// 도움말 · 용어집, 예제 고르기 화면과 따라 하기 과제를 더한다.
/// 모듈이 없으면 셸은 도움말 단추 · [?] 키 · 예제 · 따라 하기 카드와 그 메뉴 항목을 만들지 않는다.
/// </summary>
public sealed class LearningModule : IMachineModule
{
    public string Id => "openvisionlab.learning";
    public string DisplayNameKey => "Module.Learning.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IStudioMenuContribution>(new HelpMenu(StudioMenuPlacements.Help, null));
        registry.Add<IStudioMenuContribution>(new HelpMenu(StudioMenuPlacements.HelpGlossary, HelpGlossaryWindow.GlossaryTabIndex));
        registry.Add<IStudioRecipeGalleryContribution>(new GalleryContribution());
        registry.Add<IStudioLessonsContribution>(new LessonsContribution());
    }

    internal static FrameworkElement CreateGallery(SemiconductorRecipeGalleryViewModel gallery, IStudioExampleContext examples) =>
        new SemiconductorRecipeGalleryView(gallery, examples.CreateGuidePanel());

    internal static IReadOnlyList<UIElement> CreatePreviews(IEnumerable<RecipeExampleCard> cards)
    {
        var converter = new RecipeCardPictureConverter();
        return cards.Select(card => (UIElement)converter.Convert(card, typeof(UIElement), null!, CultureInfo.InvariantCulture)).ToArray();
    }

    internal static int? ChooseLesson(IStudioHost host, IReadOnlyList<TutorialLevelItem> levels) =>
        TutorialLevelsDialog.Show(host.OwnerWindow, levels);

    internal static FrameworkElement CreateLessonPanel(StudioLessons lessons)
    {
        var panel = new TutorialPanelView();
        panel.SetBinding(FrameworkElement.DataContextProperty, new Binding(nameof(StudioLessons.Current)) { Source = lessons });
        void Bind(DependencyProperty property, string path, BindingMode mode = BindingMode.OneWay) =>
            panel.SetBinding(property, new Binding(path) { Mode = mode });
        Bind(TutorialPanelView.HeaderTextProperty, nameof(IStudioLesson.HeaderText));
        Bind(TutorialPanelView.TaskProgressTextProperty, nameof(IStudioLesson.ProgressText));
        Bind(TutorialPanelView.InstructionTextProperty, nameof(IStudioLesson.InstructionText));
        Bind(TutorialPanelView.CheckTextProperty, nameof(IStudioLesson.CheckText));
        Bind(TutorialPanelView.IsCollapsedProperty, nameof(IStudioLesson.IsCollapsed), BindingMode.TwoWay);
        return panel;
    }

    private sealed class GalleryContribution : IStudioRecipeGalleryContribution
    {
        public IStudioRecipeGallery Create(IStudioHost host, IStudioExampleContext examples) => new SemiconductorRecipeGalleryViewModel(host, examples);
    }

    private sealed class LessonsContribution : IStudioLessonsContribution
    {
        public IStudioLessons Create(IStudioHost host, IStudioLessonContext context) => new StudioLessons(host, context);
    }

    /// <summary>tabIndex가 null이면 마지막에 본 탭으로 연다.</summary>
    private sealed class HelpMenu(string placementId, int? tabIndex) : IStudioMenuContribution
    {
        public string PlacementId => placementId;
        public string TitleKey => "Shell.Title.HelpGlossary";

        public ICommand CreateCommand(IStudioHost host) => new OpenHelpCommand(host, tabIndex);
    }

    private sealed class OpenHelpCommand(IStudioHost host, int? tabIndex) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
            HelpGlossaryDialogHost.Open(host.OwnerWindow, tabIndex, host);
        }
    }
}
