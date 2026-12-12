using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>편집 칸을 열어 달라는 요청. Bounds는 요청한 요소 좌표계의 사각형이다.</summary>
public sealed record SequenceStepEditRequest(string StepId, Rect Bounds);

/// <summary>
/// <see cref="Inspector.RightToolRegionView"/>가 자기 XAML을 적재하는 동안 0보다 크다. 그 사이에 만든 스텝 검사기는 첫 화면에 보이지 않으므로
/// 앱 시작 중이면 내용을 미룬다. 검사기는 시퀀스 편집 모듈에 있고, 본체는 이 값만 올리고 내린다. UI 스레드에서만 쓴다.
/// </summary>
internal static class SequenceInspectorStartup
{
    internal static int DeferContentScope;
}

/// <summary>흐름도 화면 표시. 3D 미니맵이 고른 스텝의 연필 자리를 피할 때 찾는다.</summary>
internal interface ISequenceFlowView
{
}

/// <summary>2. 시퀀스 편집의 고른 자리 편집 칸.</summary>
internal interface ISequenceEditCard
{
    event EventHandler? CloseRequested;
    event EventHandler<Vector>? MoveRequested;
    void FocusFirstField();
}

/// <summary>1단계 [스텝] 목록. 고른 스텝 줄을 [속성] 열과 잇는 띠가 그 줄을 찾는다.</summary>
internal interface ISequenceStepListView
{
    FrameworkElement? LinkedRowElement { get; }
}
