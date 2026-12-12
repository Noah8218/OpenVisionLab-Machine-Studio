using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Common;

/// <summary>IdPreview 부착 속성이 Popup 안에 넣는 미리보기 본문. 값은 DataContext(IdPreviewModel)에서만 읽는다.</summary>
public partial class IdPreviewPopupView : UserControl
{
    public IdPreviewPopupView() => InitializeComponent();
}
