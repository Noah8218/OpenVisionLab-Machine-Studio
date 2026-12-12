using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class PixelInspectionPresentation
{
    internal static string? Describe(RunCaptureRecord? capture, bool includeCoordinateFrame = true)
    {
        if (capture?.PixelInspectionCompletion is CameraPixelInspectionCompletion.Pending or CameraPixelInspectionCompletion.TimedOut or CameraPixelInspectionCompletion.Interrupted)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Camera.Pixel.Completion." + capture.PixelInspectionCompletion), capture.ExpectedMarkText ?? "—");
        return Describe(capture?.PoseMeasurement, capture?.TextReading, includeCoordinateFrame);
    }

    internal static string? Describe(CameraPoseMeasurement? pose, CameraTextReading? text, bool includeCoordinateFrame = true)
    {
        if (text is not null)
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Camera.Pixel.Result." + text.Outcome),
                text.ExpectedText, text.ReadText ?? OpenVisionLanguageService.T("Camera.Pixel.NotRead"))
                + " · " + OpenVisionLanguageService.T("Camera.Pixel.Alphabet");
        if (pose is null) return null;
        if (pose.NotMeasurableReason is not null) return OpenVisionLanguageService.T("Camera.Pixel.PoseUnreadable");
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(includeCoordinateFrame ? "Camera.Pixel.PoseResult" : "Camera.Pixel.PoseValues"),
            pose.XMillimeters?.ToString("0.###", CultureInfo.CurrentCulture), pose.ThetaDegrees?.ToString("0.###", CultureInfo.CurrentCulture), pose.CoordinateFrame);
    }
}
