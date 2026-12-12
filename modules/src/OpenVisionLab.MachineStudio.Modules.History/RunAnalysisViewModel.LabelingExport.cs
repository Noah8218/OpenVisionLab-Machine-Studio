using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed partial class RunAnalysisViewModel
{
    private RelayCommand? _openLabelingExportCommand;

    /// <summary>
    /// [Labeling으로 내보내기…](시안 recRight "학습 데이터로 내보내기"): 고른 실행 기록의 촬영으로 보낼 패키지 구성을 미리 보인다.
    /// Labeling 수신 규격이 없어 파일은 쓰지 않는다. 실행 기록을 고르지 않았으면 쓸 수 없다.
    /// </summary>
    public ICommand OpenLabelingExportCommand => _openLabelingExportCommand ??= new RelayCommand(_ => OpenLabelingExport(), _ => Selected is not null);

    /// <summary>미리보기 창 띄우기. RunHistoryView가 채우며 뷰모델은 Window를 모른다.</summary>
    internal Action<LabelingExportPreviewViewModel>? LabelingExportPrompt { get; set; }

    private void OpenLabelingExport()
    {
        if (Selected is { } entry) LabelingExportPrompt?.Invoke(new LabelingExportPreviewViewModel(entry.Record, _project(), entry.Number));
    }
}
