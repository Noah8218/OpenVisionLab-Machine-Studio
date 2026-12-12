using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class ExperimentConditionNavigation
{
    private const int ConditionSectionIndex = 3;

    internal ExperimentConditionNavigation(Func<MainViewModel?> current, Action<Action> afterViewChange)
    {
        OpenCommand = new RelayCommand(_ =>
        {
            if (current() is { } main) OpenConditionSection(main);
        });
        RefreshCommand = new RelayCommand(_ => current()?.MaterialFlowSettings.CaptureConditionEditor?.ReloadIfSourceChanged());
        AddCommand = new RelayCommand(_ =>
        {
            if (current() is not { } main ||
                main.MaterialFlowSettings.CaptureConditions is not CaptureConditionEditorViewModel editor ||
                !editor.AddCommand.CanExecute(null)) return;

            var alreadyShown = IsConditionSectionShown(main);
            OpenConditionSection(main);
            if (alreadyShown)
            {
                editor.AddCommand.Execute(null);
                return;
            }

            afterViewChange(() =>
            {
                if (ReferenceEquals(current(), main) && IsConditionSectionShown(main) && editor.AddCommand.CanExecute(null))
                    editor.AddCommand.Execute(null);
            });
        });
    }

    internal ICommand OpenCommand { get; }
    internal ICommand RefreshCommand { get; }
    internal ICommand AddCommand { get; }

    private static bool IsConditionSectionShown(MainViewModel main) =>
        main.Navigation is { IsExperimentWorkspace: true, IsExperimentFaultConditionMode: true, SelectedExperimentTabIndex: 0, SelectedExperimentCaptureSectionIndex: ConditionSectionIndex };

    private static void OpenConditionSection(MainViewModel main)
    {
        main.Navigation.SelectedExperimentTabIndex = 0;
        main.Navigation.SelectedExperimentCaptureSectionIndex = ConditionSectionIndex;
    }
}
