using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>Arranges a leading group and a trailing action group on one row while their measured widths fit.</summary>
public sealed class OvlToolbarPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        if (InternalChildren.Count == 0) return new Size();
        InternalChildren[0].Measure(new Size(availableSize.Width, double.PositiveInfinity));
        if (InternalChildren.Count > 1)
            InternalChildren[1].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        var tabs = InternalChildren[0].DesiredSize;
        var actions = InternalChildren.Count > 1 ? InternalChildren[1].DesiredSize : new Size();
        var wraps = tabs.Width + actions.Width > availableSize.Width;
        var width = wraps ? Math.Max(tabs.Width, actions.Width) : tabs.Width + actions.Width;
        var height = wraps ? tabs.Height + actions.Height : Math.Max(tabs.Height, actions.Height);
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (InternalChildren.Count == 0) return finalSize;
        var tabs = InternalChildren[0];
        var actions = InternalChildren.Count > 1 ? InternalChildren[1] : null;
        var actionWidth = actions?.DesiredSize.Width ?? 0;
        var wraps = actions is not null && tabs.DesiredSize.Width + actionWidth > finalSize.Width;
        var tabsHeight = wraps ? tabs.DesiredSize.Height : finalSize.Height;
        tabs.Arrange(new Rect(0, 0, Math.Min(tabs.DesiredSize.Width, finalSize.Width), tabsHeight));
        if (actions is not null)
        {
            var width = Math.Min(actionWidth, finalSize.Width);
            var top = wraps ? tabsHeight : 0;
            actions.Arrange(new Rect(finalSize.Width - width, top, width, Math.Max(0, finalSize.Height - top)));
        }
        return finalSize;
    }
}
