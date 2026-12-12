using System.Globalization;

namespace OpenVisionLab.Machine.Core.Sequences;

public readonly record struct AnalogSequenceRange(double Minimum, double Maximum)
{
    public bool Contains(double value) => Minimum <= value && value <= Maximum;

    public static bool TryParse(string? text, out AnalogSequenceRange range)
    {
        range = default;
        var parts = text?.Split(';');
        if (parts is not { Length: 2 }
            || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var minimum)
            || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var maximum)
            || !double.IsFinite(minimum) || !double.IsFinite(maximum) || minimum > maximum)
            return false;

        range = new AnalogSequenceRange(minimum, maximum);
        return true;
    }
}
