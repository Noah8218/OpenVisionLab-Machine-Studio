using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AvalonDock;

namespace OpenVisionLab.Wpf.Docking;

internal static class DockChromeTheme
{
    public static void Apply(DockingManager manager, bool dark)
    {
        if (!manager.Resources.Contains("DockTab"))
        {
            var chrome = new ResourceDictionary { Source = new Uri("/OpenVisionLab.Wpf.Docking;component/DockChrome.xaml", UriKind.Relative) };
            manager.Resources.MergedDictionaries.Add(chrome);
            manager.AnchorablePaneControlStyle = (Style)chrome["DockTools"];
            manager.DocumentPaneControlStyle = (Style)chrome["DockDocuments"];
        }
        var background = new SolidColorBrush(dark ? Color.FromRgb(0x23, 0x27, 0x30) : Color.FromRgb(0xF3, 0xF5, 0xF8));
        var foreground = new SolidColorBrush(dark ? Color.FromRgb(0xE8, 0xED, 0xF4) : Color.FromRgb(0x20, 0x2A, 0x38));
        // 2026-12-05 C 룩 카드: 관리자 바탕은 칸 사이 간격 색(Ovl.pane-gap)이다. 칸 카드 · 분할선 사이로 이 색이 보인다. 떠 있는 창 · 자동 숨김 칸은 아래 Dock.* 색을 그대로 쓴다.
        manager.SetResourceReference(Control.BackgroundProperty, "Ovl.pane-gap");
        manager.Foreground = foreground;
        manager.Resources["Dock.Background"] = background;
        manager.Resources["Dock.Foreground"] = foreground;
        manager.Resources["Dock.Selected"] = new SolidColorBrush(dark ? Color.FromRgb(0x32, 0x3E, 0x51) : Color.FromRgb(0xDF, 0xE9, 0xF7));
        manager.Resources["Dock.Hover"] = new SolidColorBrush(dark ? Color.FromRgb(0x3D, 0x49, 0x5C) : Color.FromRgb(0xE5, 0xED, 0xF7));
        manager.Resources["Dock.Accent"] = new SolidColorBrush(dark ? Color.FromRgb(0x77, 0xB7, 0xFF) : Color.FromRgb(0x21, 0x65, 0xBA));
        manager.Resources["Dock.Disabled"] = new SolidColorBrush(dark ? Color.FromRgb(0xA6, 0xB0, 0xBE) : Color.FromRgb(0x64, 0x70, 0x80));
        manager.Resources["Dock.Grip"] = new SolidColorBrush(dark ? Color.FromRgb(0x5A, 0x66, 0x78) : Color.FromRgb(0xB4, 0xBE, 0xCB));
        if (!manager.Resources.Contains("Dock.GripVisibility")) manager.Resources["Dock.GripVisibility"] = Visibility.Collapsed;
        manager.Resources[SystemColors.ControlBrushKey] = background;
        manager.Resources[SystemColors.ControlTextBrushKey] = foreground;
        manager.Resources[SystemColors.WindowBrushKey] = background;
        manager.Resources[SystemColors.WindowTextBrushKey] = foreground;
        manager.Resources[SystemColors.GrayTextBrushKey] = manager.Resources["Dock.Disabled"];
        manager.Resources[SystemColors.ControlDarkBrushKey] = manager.Resources["Dock.Selected"];
        manager.Resources[SystemColors.ActiveCaptionBrushKey] = manager.Resources["Dock.Selected"];
        manager.Resources[SystemColors.InactiveCaptionBrushKey] = background;
        manager.Resources[SystemColors.GradientActiveCaptionBrushKey] = manager.Resources["Dock.Selected"];
        manager.Resources[SystemColors.GradientInactiveCaptionBrushKey] = background;
        manager.Resources[SystemColors.ActiveCaptionTextBrushKey] = foreground;
        manager.Resources[SystemColors.InactiveCaptionTextBrushKey] = foreground;
        manager.Resources[SystemColors.HighlightBrushKey] = manager.Resources["Dock.Accent"];
    }
}
