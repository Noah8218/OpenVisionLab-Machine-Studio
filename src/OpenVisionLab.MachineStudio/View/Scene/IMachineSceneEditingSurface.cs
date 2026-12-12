namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 편집 요청(선택 · 이동 · 마퀴 · 변형 · 라이브러리 놓기)을 이벤트로 내는 뷰포트 공용 면.
/// 사선 뷰포트와 GL 3D 뷰포트가 같은 명령 Behavior에 붙도록 한다.
/// </summary>
public interface IMachineSceneEditingSurface
{
    event EventHandler<MachineSceneSelectionRequestedEventArgs>? SelectionRequested;
    event EventHandler<MachineSceneMoveRequestedEventArgs>? MoveRequested;
    event EventHandler<MachineSceneMarqueeSelectionRequestedEventArgs>? MarqueeSelectionRequested;
    event EventHandler<MachineSceneTransformRequestedEventArgs>? TransformRequested;
    event EventHandler<MachineSceneLibraryComponentDropRequestedEventArgs>? LibraryComponentDropRequested;
}
