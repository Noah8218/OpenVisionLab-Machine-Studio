namespace OpenVisionLab.Wpf.Docking;

public enum DockPaneKind { Document, Tool }
public enum DockSide { Left, Right, Top, Bottom }

/// <summary>The caller owns the content instance and its DataContext; the host owns only its docking placement.</summary>
/// <param name="Column">
/// Side tools with the same <paramref name="Column"/> share one column; a different column becomes its own column next to the
/// document (the default <c>null</c> column is the outermost one, as before). Used by 2. 시퀀스 편집 to stack 3D and device
/// tracks in a column of their own while the explorer keeps the outer column (시안 v24 도킹 기본 배치).
/// </param>
/// <param name="Weight">When positive, the pane's height inside its column is this star weight instead of <paramref name="Size"/> pixels.</param>
public sealed record DockPane(string Id, string Title, object Content, DockPaneKind Kind = DockPaneKind.Tool,
    DockSide Side = DockSide.Right, double Size = 280, bool IsVisible = true, string? Group = null, bool CanClose = true,
    string? Column = null, double Weight = 0);

public sealed class DockPaneVisibilityChangedEventArgs(string id, bool isVisible) : EventArgs
{
    public string Id { get; } = id;
    public bool IsVisible { get; } = isVisible;
}
