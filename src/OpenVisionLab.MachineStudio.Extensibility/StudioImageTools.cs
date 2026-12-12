using System.Windows;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>이미지 도구 모듈이 여는 본문 화면.</summary>
public enum StudioImageScreen { None, ImageSet, LineBuffer }

/// <summary>본문을 덮는 이미지 도구 화면을 등록한다. 없으면 셸은 메뉴 항목도 만들지 않는다.</summary>
public interface IStudioImageToolsContribution
{
    IStudioImageTools Create(IStudioHost host, IStudioImageToolsContext context);
}

/// <summary>이미지 도구 화면. 모든 멤버는 UI 스레드에서 쓴다.</summary>
public interface IStudioImageTools
{
    /// <summary>메뉴가 이름으로 묶는 화면 모델(OpenCommand).</summary>
    object ImageSetBatch { get; }

    /// <summary>메뉴가 이름으로 묶는 화면 모델(OpenCommand).</summary>
    object LineBuffer { get; }

    /// <summary>화면을 열거나(None이면) 닫아 달라는 요청. 셸은 본문 위 자리의 보임만 바꾼다.</summary>
    event Action<StudioImageScreen>? ScreenRequested;

    /// <summary>셸 창마다 한 번 부른다. 셸 창을 바꾸거나 닫을 때는 <see cref="DetachView"/>를 부른다.</summary>
    FrameworkElement CreateView();

    void DetachView();

    /// <summary>레시피를 바꾸거나 셸을 닫을 때: 문서에 딸린 초안 · 결과를 버린다.</summary>
    void ResetDocument();

    void RefreshLocalization();
}

/// <summary>이미지 도구 화면이 셸에 묻거나 부탁하는 것.</summary>
public interface IStudioImageToolsContext
{
    /// <summary>비전 화면에 보이는 지금 레시피의 촬영 영상. 쓸 수 없으면 ErrorKey에 이유의 문구 키를 준다.</summary>
    (CameraCaptureSelection? Selection, NumericalCameraInput? Input, string? ErrorKey) ReadDisplayedCapture();

    bool CanAddCaptureCondition { get; }

    /// <summary>촬영 조건 편집 화면으로 옮겨 새 조건을 더한다. 이미지 도구 화면은 셸이 닫는다.</summary>
    void AddCaptureCondition();

    /// <summary>스테이션 사이 버퍼 연결을 레시피에 더하고 되돌리기 한 건으로 남긴다.</summary>
    bool AddStationLink(string fromId, string toId, int capacity);

    /// <summary>스테이션 첫 유닛의 시퀀스를 연다.</summary>
    bool OpenStationSteps(string stationId);

    /// <summary>유닛 구성을 바꾸는 장비 작업 화면을 연다.</summary>
    void OpenEquipment();
}
