using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>해당 셸의 행 높이만 덮어쓴다. 기본 간격은 테마의 값을 그대로 사용한다.</summary>
public static class WorkspaceRowSpacing
{
    public static readonly DependencyProperty DensityProperty = DependencyProperty.RegisterAttached(
        "Density", typeof(WorkspaceDensity), typeof(WorkspaceRowSpacing),
        new PropertyMetadata(WorkspaceDensity.Normal, OnDensityChanged));

    public static WorkspaceDensity GetDensity(DependencyObject element) => (WorkspaceDensity)element.GetValue(DensityProperty);
    public static void SetDensity(DependencyObject element, WorkspaceDensity value) => element.SetValue(DensityProperty, value);

    private static void OnDensityChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var resources = ((FrameworkElement)sender).Resources;
        Apply("Ovl.Size.Row", 28, 40);
        Apply("Ovl.Size.Row.Item", 36, 48);
        Apply("Ovl.Size.Table.Row", 24, 36);

        void Apply(string key, double compact, double comfortable)
        {
            switch ((WorkspaceDensity)args.NewValue)
            {
                case WorkspaceDensity.Compact: resources[key] = compact; break;
                case WorkspaceDensity.Comfortable: resources[key] = comfortable; break;
                default: resources.Remove(key); break;
            }
        }
    }
}
