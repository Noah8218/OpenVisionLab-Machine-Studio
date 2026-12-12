using System.Windows;
using System.Windows.Controls;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>
/// 3. 비전 설정의 카메라 속성(시안 v24 V03 · V04 · V05). 오른쪽 속성 열의 [이미지·판정 조정] 아래 도킹 칸으로 보인다.
/// 칸 · 명령은 예전 목록 카드와 같고(바인딩만 고른 카메라 기준), DataContext는 MainViewModel이다.
/// </summary>
public partial class InspectionCameraPropertiesView : UserControl
{
    private CameraCommissioningViewModel? _camera;

    public InspectionCameraPropertiesView()
    {
        InitializeComponent();
        Loaded += (_, _) => AttachCamera((DataContext as MainViewModel)?.Camera);
        Unloaded += (_, _) => AttachCamera(null);
        DataContextChanged += (_, _) =>
        {
            if (IsLoaded) AttachCamera((DataContext as MainViewModel)?.Camera);
        };
    }

    private void AttachCamera(CameraCommissioningViewModel? camera)
    {
        if (_camera is not null) _camera.AppliedApprovedHeightSettingsRequested -= OnApprovedHeightSettingsRequested;
        _camera = camera;
        if (_camera is not null) _camera.AppliedApprovedHeightSettingsRequested += OnApprovedHeightSettingsRequested;
    }

    private void OnApprovedHeightSettingsRequested()
    {
        InspectionCameraGroupState.Current.IsCaptureExpanded = true;
        InspectionCameraCaptureSetupExpander.IsExpanded = true;
        InspectionCameraSourceSettings.ShowApprovedHeightSettings();
    }

    /// <summary>영상 머리 [이미지 소스 수정]: 촬영 구성 펼침을 열고 [찾아보기]로 초점을 옮긴다. 칸을 보이게 하는 것은 셸이 먼저 한다.</summary>
    internal void ShowCameraSource()
    {
        // 촬영 구성은 V04 "촬영" 묶음 안에 있다. 사용자가 접어 두었으면 먼저 편다.
        InspectionCameraGroupState.Current.IsCaptureExpanded = true;
        UpdateLayout();
        InspectionCameraCaptureSetupExpander.IsExpanded = true;
        InspectionCameraCaptureSetupExpander.UpdateLayout();
        InspectionCameraCaptureSetupExpander.BringIntoView();
        if (InspectionCameraSourceSettings.FindName("BrowseCameraSourceButton") is Button browse)
        {
            browse.BringIntoView();
            browse.Focus();
            // 펼친 직후 칸 높이가 몇 차례 더 바뀌어(내용 생성 · 줄바꿈) 먼저 맞춘 스크롤이 단추 높이만큼 어긋날 수 있다. 배치가 끝난 뒤 한 번 더 맞춘다.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(browse.BringIntoView));
        }
    }
}
