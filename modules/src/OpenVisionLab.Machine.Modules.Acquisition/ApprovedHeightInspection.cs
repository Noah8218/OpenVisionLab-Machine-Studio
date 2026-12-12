using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Vision.Generation;

namespace OpenVisionLab.Machine.Simulation.Camera;

/// <summary>Local inspection of the calibrated, valid points in an approved captured raster.</summary>
internal static class ApprovedHeightInspector
{
    internal static ApprovedHeightInspection Prepare(NumericalCameraInput input, GenerationHeightGeometry? geometry, double limit)
    {
        if (geometry is not { IsCalibrated: true, ReferenceZ: double reference } || !Enum.IsDefined(geometry.Unit))
            throw new ArgumentException("ApprovedHeightCalibrationRequired");
        double scale = geometry.ZScale!.Value;

        // Compare in the archive's Float32 sample domain, including the representable boundary.
        float lower = (float)(reference - limit / scale), upper = (float)(reference + limit / scale);
        if (!float.IsFinite(lower) || !float.IsFinite(upper) || lower >= upper)
            throw new ArgumentException("ApprovedHeightLimitOutOfRange");

        var mask = input.Frame.RawRaster!.ValidityMask;
        int valid = 0;
        double minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;
        for (int index = 0; index < input.Samples.Count; index++)
        {
            double value = input.Samples[index];
            if (mask?[index] == 0 || !double.IsFinite(value)) continue;
            valid++;
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }

        bool measurable = valid > 0;
        var measurement = new HeightMapMeasurement(geometry.XPitchMm!.Value, geometry.YPitchMm!.Value,
            valid, input.Samples.Count - valid, measurable ? (maximum - reference) * scale : null,
            measurable ? null : HeightMapNotMeasurableReason.AllSamplesInvalid)
        {
            MaximumDeviationMillimeters = measurable ? HeightMapMeasurement.MaximumDeviation(minimum, maximum, reference) * scale : null,
            DeviationLimitMillimeters = limit,
            ReferencePlaneRaw = reference,
            MillimetersPerRawUnit = scale,
        };
        return new(measurement, measurable && minimum >= lower && maximum <= upper);
    }

    internal static NumericalCameraInput Bind(NumericalCameraInput input, VirtualCameraFrameEvidence frame, string cameraId, string recipeId,
        HeightMapMeasurement measurement, bool withinLimit)
    {
        var inspection = measurement.NotMeasurableReason is null ? new VirtualCameraInspectionEvidence(
            "approved-height/" + frame.FrameId, frame.FrameId, cameraId, recipeId, frame.FrameId,
            withinLimit ? PlaceholderInspectionDecision.Pass : PlaceholderInspectionDecision.Fail,
            "ApprovedHeightDeviation", new Dictionary<string, double>
            {
                ["peak"] = measurement.PeakMillimeters!.Value,
                ["Maximum deviation (mm)"] = measurement.MaximumDeviationMillimeters!.Value,
                ["Deviation limit (mm)"] = measurement.DeviationLimitMillimeters!.Value,
            }) : null;
        return input.BindHeightMeasurement(frame, inspection, measurement);
    }
}
