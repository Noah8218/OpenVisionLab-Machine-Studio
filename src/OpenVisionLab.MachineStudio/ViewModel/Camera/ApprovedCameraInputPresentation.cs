using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class ApprovedCameraInputPresentation
{
    internal static string? ProductSampleText(RunCaptureRecord? capture)
    {
        if (capture?.ProductSample is not { } sample) return null;
        if (sample.Visibility == ProductSampleVisibility.Normal) return OpenVisionLanguageService.T("Vision.ProductSample.Normal");
        string key = sample.Visibility == ProductSampleVisibility.Hidden
            ? "Vision.ProductSample.HiddenRecord" : "Vision.ProductSample.VisibleRecord";
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), sample.DefectKind, sample.SampleKey);
    }

    internal static string? HeightResultText(RunCaptureRecord? capture) =>
        capture?.HeightMapMeasurement is { MaximumDeviationMillimeters: double measured, DeviationLimitMillimeters: double limit }
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.ApprovedHeight.Result"), measured, limit) : null;

    internal static string HeightValidityText(HeightMapMeasurement measurement) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Vision.ApprovedHeight.ValidSamples"),
            measurement.ValidSampleCount, (long)measurement.ValidSampleCount + measurement.InvalidSampleCount);

    internal static string HeightFaultText(MachineProjectDocument? project, HeightAcquisitionFault fault)
    {
        string camera = project is null ? OpenVisionLanguageService.T("ScreenName.UnknownDevice") : RunResultSummaryViewModel.CameraName(project, fault.CameraId);
        return $"{camera} · {HeightValidityText(fault.Measurement)} · "
            + OpenVisionLanguageService.T("Camera.HeightMap.NotMeasurable." + fault.Measurement.NotMeasurableReason);
    }
}
