using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Simulation.Layout;
using static OpenVisionLab.Machine.Simulation.Layout.LayoutClearance;
using static OpenVisionLab.OpenVisionLanguageService;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class LayoutClearanceText
{
    internal static string Describe(LayoutClearance report, IReadOnlyDictionary<string, string> tags)
    {
        var selected = report.Selected;
        var lines = new List<string> { $"{Name(selected.Part)} · {Format("Layout.Clearance.Height", selected.Bottom, selected.Top)}{Estimate(selected)}" };
        if (selected.Motion is { } motion) lines.Add(Range(motion));
        if (selected.Unknown != Limit.None) lines.Add(Reason(selected.Unknown));

        var hits = report.Comparisons.Where(item => item.Contact != Plane.Separate)
            .OrderByDescending(item => item.Contact == Plane.Overlap && item.VerticalOverlap > 0)
            .ThenBy(item => item.CheckPurpose).ThenByDescending(item => item.VerticalOverlap).ToArray();
        if (hits.Length == 0) lines.Add(T("Layout.Clearance.Empty"));
        foreach (var hit in hits)
        {
            var part = hit.Other;
            string phase = T(hit.DuringTravel ? "Layout.Clearance.Travel" : "Layout.Clearance.Placed");
            string vertical = hit.VerticalOverlap switch
            {
                > 0 => Format("Layout.Clearance.Overlap", hit.VerticalOverlap),
                < 0 => Format("Layout.Clearance.Gap", -hit.VerticalOverlap),
                _ => T("Layout.Clearance.Level")
            };
            string edge = hit.Contact == Plane.Edge ? T("Layout.Clearance.Edge") + " · " : string.Empty;
            string purpose = hit.CheckPurpose && hit.VerticalOverlap > 0 ? " · " + T("Layout.Clearance.Purpose") : string.Empty;
            lines.Add($"{Name(part.Part)} · {phase} · {edge}{vertical}{Estimate(part)}{purpose}");
            if (hit.DuringTravel && part.Motion is { } other) lines.Add("  " + Range(other));
        }
        foreach (var item in report.Comparisons.Where(item => item.Other.Unknown != Limit.None))
            lines.Add($"{Name(item.Other.Part)} · {Reason(item.Other.Unknown)}");

        lines.Add(T("Layout.Clearance.Scope"));
        return string.Join(Environment.NewLine, lines);

        string Name(LayoutComponentDefinition part) =>
            tags.TryGetValue(part.Id, out var tag) && tag.Length > 0 ? $"{tag} · {part.Name}" : part.Name;

        string Range(Travel motion) => motion.Stage is { } stage
            ? $"{Name(stage)} · {Format("Layout.Clearance.Axis", motion.Min, motion.Max, motion.Home, motion.Rotation)}"
            : Format("Layout.Clearance.Cylinder", motion.Max, motion.Rotation);
    }

    private static string Estimate(Body body) => body.Part.VerticalEnvelope is null ? " · " + T("Layout.Clearance.Estimate") : string.Empty;

    private static string Reason(Limit limit) => T(limit switch
    {
        Limit.Axis => "Layout.Clearance.NoAxis",
        Limit.Stroke => "Layout.Clearance.NoStroke",
        Limit.Mount => "Layout.Clearance.NoMount",
        _ => "Layout.Clearance.Articulated"
    });

    private static string Format(string key, params double[] values) =>
        string.Format(CultureInfo.CurrentCulture, T(key), values.Select(value =>
            value.ToString("G9", CultureInfo.CurrentCulture)).ToArray());
}
