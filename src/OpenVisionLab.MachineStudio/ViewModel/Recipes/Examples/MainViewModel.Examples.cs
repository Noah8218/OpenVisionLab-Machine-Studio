using System.Globalization;
using System.IO;
using System.Windows;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 예제 복사본 열기와, 예제 고르기 화면 모듈(1-d)에 주는 창구.
public sealed partial class MainViewModel
{
    private bool _isOpeningExample;

    /// <summary>예제 고르기 화면. 모듈이 없으면 null이고 시작 화면 카드 · 메뉴 항목도 없다.</summary>
    public IStudioRecipeGallery? RecipeGallery { get; }

    public bool HasRecipeGallery => RecipeGallery is not null;

    internal bool IsRecipeGalleryOpen => RecipeGallery is { IsOpen: true };

    internal bool IsExampleBusy => _isOpeningExample || RecipeGallery is { IsBusy: true };

    private IStudioRecipeGallery? CreateRecipeGallery() =>
        MachineModules.Current.GetAll<IStudioRecipeGalleryContribution>().FirstOrDefault()?.Create(StudioHost, new StudioExampleContext(this));

    /// <summary>예제 폴더의 파일 하나를 복사본으로 연다. 실패 원인은 알림으로 보이고, 사용자가 취소하면 조용히 끝난다.</summary>
    internal async Task<bool> OpenBundledExampleAsync(string fileName)
    {
        if (_disposed || IsExampleBusy) return false;
        if (RecipeExampleFolders.Find(fileName) is not { } sourcePath)
        {
            ShowToast(OpenVisionLanguageService.T("Gallery.LoadFailed"));
            return false;
        }

        try
        {
            var name = RecipeExampleList.Load().FirstOrDefault(entry => string.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase))?.DisplayCaption
                ?? Path.GetFileNameWithoutExtension(fileName);
            return await OpenExampleCopyAsync(sourcePath, name, null, fromCard: false);
        }
        catch (Exception exception)
        {
            if (!_disposed) ShowToast(exception.Message);
            return false;
        }
    }

    internal async Task<bool> OpenExampleCopyAsync(string sourcePath, string displayName, string? destinationPath, bool fromCard)
    {
        if (_disposed || _isOpeningExample) return false;
        _isOpeningExample = true;
        try
        {
            var lessonCopy = fromCard ? Lessons?.BeginExampleCopy() : null;
            if (!TryResolvePendingPlacementDraft()) return false;
            bool copied = false;
            try
            {
                copied = await _projectLifecycle.CreateExampleCopyAsync(sourcePath, destinationPath,
                    lessonCopy is null ? null : lessonCopy.Opening);
            }
            finally
            {
                if (!copied) lessonCopy?.Complete(copied: false);
            }
            if (!copied || _disposed) return false;

            Navigation.EnterEquipmentAuthoring();
            StatusMessage = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Gallery.CopySucceeded"), displayName);
            _runtimeObservabilityJournal.Log("Project", $"Created example copy · {displayName}");
            lessonCopy?.Complete(copied);
            return true;
        }
        finally { _isOpeningExample = false; }
    }

    private sealed class StudioExampleContext : IStudioExampleContext
    {
        private readonly MainViewModel _main;

        internal StudioExampleContext(MainViewModel main)
        {
            _main = main;
            if (main.Lessons is { } lessons) lessons.PropertyChanged += (_, _) => GuideChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler? GuideChanged;
        public IReadOnlyList<string> Folders => RecipeExampleFolders.All;
        public string? FileForCard(string cardTitle) => RecipeExampleList.FileForCard(cardTitle);
        public Task<bool> OpenCopyAsync(string sourcePath, string displayName, string? destinationPath, bool fromCard) =>
            _main.OpenExampleCopyAsync(sourcePath, displayName, destinationPath, fromCard);
        public StudioBuildInfo Build => new(BuildIdentity.Current, BuildIdentity.Compact, BuildIdentity.SourceCommit, BuildIdentity.SourceState, BuildIdentity.IsExactCommit);
        public TimeSpan ValidationTimeBudget => RecipeDryRunLimits.FullRecipeTimeBudget;
        public string StepName(MachineProjectDocument project, string sequenceId, string stepId) => ScreenNames.Step(project, sequenceId, stepId);
        public string SequenceName(MachineProjectDocument project, string sequenceId) => ScreenNames.Sequence(project, sequenceId);
        public string AlarmMessage(MachineProjectDocument project, SequenceExecutionError error) => RuntimeAlarmBandViewModel.AlarmMessage(project, error);
        public Func<string, int, byte[]> HeightAssetReader(string projectPath) => new RegisteredHeightAssetReader(projectPath).Read;
        public bool IsGuideChoosingExample => _main.Lessons is { IsChoosingExample: true };

        public FrameworkElement? CreateGuidePanel() => _main.Lessons?.CreatePanel();
    }
}
