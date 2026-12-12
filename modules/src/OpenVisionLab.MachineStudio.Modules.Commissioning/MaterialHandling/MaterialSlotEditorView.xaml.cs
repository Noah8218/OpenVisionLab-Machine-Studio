using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Scene;

public partial class MaterialSlotEditorView : UserControl, IMaterialSlotEditorView
{
    public MaterialSlotEditorView() => InitializeComponent();

    private void OnEditingPositionChanged(object sender, SelectionChangedEventArgs e) => PositionScroll?.ScrollToTop();

    void IMaterialSlotEditorView.OpenReceivingTargets(MaterialPositionSettingsViewModel position)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsVisible || !ReferenceEquals(PositionEditor.Content, position)) return;
            PositionEditor.UpdateLayout();
            var template = PositionEditor.ContentTemplate;
            if (template.FindName("SlotSettings", PositionEditor) is not Expander slots) return;
            slots.IsExpanded = true;
            slots.UpdateLayout();
            if (template.FindName("ReceivingUnitSelector", PositionEditor) is Control unit) unit.Focus();
            if (template.FindName("ReceivingTargets", PositionEditor) is FrameworkElement targets) targets.BringIntoView();
        }));
    }
}
