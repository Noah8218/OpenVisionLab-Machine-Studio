using System.Windows;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 장면 위 겹침 층(시퀀스 스텝 번호)과 장면 도구(확대 · 맞춤 · 미니맵 · 선택 가운데 맞춤)가 뷰포트 종류와 상관없이 쓰는 면.
/// 사선 2D 뷰포트(<see cref="MachineSceneViewport"/>)와 GL 3D 뷰포트(<see cref="MachineScene3DViewport"/>)가 같이 구현한다.
/// 한 칸에 두 뷰포트가 겹쳐 있으면(3D 기본, 평면 보기 · GL 실패 때 2D) 보이는 쪽(<see cref="IsVisible"/>)을 쓴다.
/// </summary>
public interface IMachineSceneView
{
    /// <summary>
    /// 장면 한 장을 다 그린 뒤. 2D는 DrawingVisual을 채운 직후, 3D는 GL 프레임을 비트맵에 옮기고 이름표를 놓은 직후에 낸다.
    /// 겹침 층은 이 때 <see cref="GetRenderedItemBounds"/>로 같은 시점의 자리를 읽어 다시 그린다(3D는 그리기가 비동기라 시점 변경 때가 아니라 이 때 읽어야 번호가 그림보다 늦지 않다).
    /// </summary>
    event EventHandler? SceneRendered;

    bool IsVisible { get; }

    /// <summary>마지막으로 그린 시점 기준 항목(LayoutItem.Id)의 화면 경계(뷰포트 좌표). 그린 적이 없거나 장면에 없으면 null.</summary>
    Rect? GetRenderedItemBounds(string itemId);

    /// <summary>[+] · [−]: 뷰포트 가운데를 기준으로 휠 한 칸만큼 확대 · 축소한다.</summary>
    bool ZoomAtCenter(int wheelDelta);

    /// <summary>[맞춤] · 두 번 누르기: 기본 시점으로 장면 전체를 맞춘다.</summary>
    void FitToLayout();

    /// <summary>지정한 장치들을 감싸는 범위의 가운데로 시점을 옮긴다(배율 · 각도 그대로). 장면에 있는 장치가 없으면 false.</summary>
    bool CenterOnItems(IReadOnlyCollection<string> itemIds);
}
