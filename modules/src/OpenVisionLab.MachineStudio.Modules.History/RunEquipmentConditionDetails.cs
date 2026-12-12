using System.Globalization;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal static class RunEquipmentConditionDetails
{
    public static string? Format(SimulationExecutionConditionEvent item, MachineRunRecord record, int runNumber, MachineProjectDocument recipe)
    {
        var raw = item.RawValue.Split(';');
        var observed = item.AppliedValue.Split(';');
        string details;
        switch (item.Kind)
        {
            case SimulationExecutionConditionKind.RobotPickupFailure:
            case SimulationExecutionConditionKind.RobotCarryDrop:
                details = Line("GripResult", State(observed, "grip"), State(observed, "held"),
                    State(raw, "feedback"), State(observed, "feedback"), State(observed, "delivered"),
                    Number(observed, "x"), Number(observed, "y"));
                if (item.Phase == "GripFeedback") details = T("GripFeedback") + " · " + details;
                break;
            case SimulationExecutionConditionKind.HandoffAcknowledgementOmission:
                details = Line("HandoffResult", State(observed, "accepted"), State(raw, "ack"), State(observed, "ack"));
                break;
            case SimulationExecutionConditionKind.ConveyorMaterialSlip:
                details = item.Phase == "SlipEntry"
                    ? Line("SlipEntry", Number(raw, "percent"))
                    : Line("SlipResult", Number(raw, "encoder"), Number(observed, "material"),
                        Number(observed, "difference"), Number(observed, "percent"));
                if (item.InstanceId is { } productId)
                {
                    var captures = record.Captures.Count(capture => capture.ProductId == productId);
                    details += " · " + Line("ProductCaptures", captures);
                }
                break;
            case SimulationExecutionConditionKind.DigitalOutputPulseOmission:
            case SimulationExecutionConditionKind.DigitalOutputDelay:
                details = Line("OutputResult", State(raw, "signal"), State(observed, "signal"),
                    Status(Value(observed, "reason") ?? (item.Phase == "OutputDelivered" ? "delivered" : null)));
                details += DelayText(observed);
                break;
            case SimulationExecutionConditionKind.AxisMotionBlocked:
            case SimulationExecutionConditionKind.AxisFollowingError:
            case SimulationExecutionConditionKind.AxisServoAlarm:
            case SimulationExecutionConditionKind.CylinderTravelBlocked:
            case SimulationExecutionConditionKind.CylinderExtendedSensorLost:
                details = Line("FaultTransition", Status(item.Phase), Status(Value(observed, "fault")));
                if (Value(raw, "position") is not null)
                    details += " · " + Line("AxisCommand", Number(raw, "position"), Number(raw, "target"));
                if (Value(raw, "command") is not null)
                    details += " · " + Line("CylinderCommand", State(raw, "command"));
                break;
            case SimulationExecutionConditionKind.AxisOriginOffset:
                details = Line("AxisOffset", Number(raw, "target"), Number(observed, "machineTarget"),
                    Number(observed, "offset"), Number(observed, "position"));
                break;
            case SimulationExecutionConditionKind.AnalogInputExcursion:
            case SimulationExecutionConditionKind.AnalogInputDrift:
                details = Line("AnalogInput", Status(item.Phase), Number(raw, "value"), Number(observed, "value"),
                    Value(observed, "unit") ?? Value(raw, "unit") ?? string.Empty);
                if (Value(observed, "ready") is not null)
                    details += " · " + Line("PressureReady", State(observed, "ready"));
                if (Value(observed, "comparison") is { } comparison)
                    details += " · " + Line("AnalogComparison", Number(observed, "minimum"), Number(observed, "maximum"), T("State." + comparison));
                break;
            case SimulationExecutionConditionKind.CameraTriggerOmission:
            case SimulationExecutionConditionKind.CameraTriggerDelay:
                details = Line("CameraTrigger", Status(item.Phase), Status(Value(observed, "delivery")));
                details += DelayText(observed);
                if (Value(raw, "basis") is { } basis)
                    details += " · " + Line("TriggerBasis", Status(basis));
                if (Value(raw, "materialX") is not null)
                    details += " · " + Line("MaterialX", Number(raw, "materialX"));
                if (Value(raw, "encoder") is not null)
                    details += " · " + Line("EncoderPosition", Number(raw, "encoder"));
                if (Value(raw, "axisPosition") is not null)
                    details += " · " + Line("AxisPosition", Number(raw, "axisPosition"));
                if (Value(observed, "acquisition") is { } actualCapture)
                    details += " · " + ScreenNames.Capture(actualCapture);
                if (FindCameraTriggerStep(record, item) is
                    { FailureCode: "CameraTriggerFailed", EndTime: { } failed } trigger)
                    details += " · " + (trigger.StopTime is { } stopped
                        ? Line("CameraTriggerStopped", failed.TotalSeconds, stopped.TotalSeconds)
                        : Line("CameraTriggerFailed", failed.TotalSeconds));
                break;
            case SimulationExecutionConditionKind.ExternalInspectionResponseDelay:
            case SimulationExecutionConditionKind.ExternalInspectionResponseOmission:
            case SimulationExecutionConditionKind.ExternalInspectionResponseRejection:
            case SimulationExecutionConditionKind.ExternalInspectionResponseDuplicate:
                details = Line("InspectionResponse", Status(item.Phase), ScreenNames.Capture(Value(raw, "acquisition")),
                    Status(Value(observed, "response")));
                details += DelayText(observed);
                if (Value(observed, "duplicate") == "true") details += " · " + T("DuplicateScheduled");
                if (Value(observed, "reason") is { } reason)
                    details += " · " + Line("InspectionResponseReason", Status(reason));
                break;
            default:
                return null;
        }

        return item.InstanceId is null ? details : ScreenNames.Product(record, item.InstanceId, runNumber, recipe) + " · " + details;
    }

    internal static RunConditionStepRecord? FindCameraTriggerStep(MachineRunRecord record, SimulationExecutionConditionEvent item)
    {
        if (item.Kind is not (SimulationExecutionConditionKind.CameraTriggerOmission or SimulationExecutionConditionKind.CameraTriggerDelay)
            || !item.Applied || item.Phase is not ("CameraTriggerAccepted" or "CameraTriggerDelivered")
            || item.SequenceId is null || item.StepId is null || record.ConditionSteps is null)
            return null;
        var matches = record.ConditionSteps.Where(step => step.SequenceId == item.SequenceId && step.StepId == item.StepId
            && step.TargetIds.Contains(item.TargetId, StringComparer.Ordinal) && step.ProductId == item.InstanceId
            && item.SimulationTime > step.StartTime && (step.EndTime is null || item.SimulationTime <= step.EndTime)).Take(2).ToArray();
        return matches is [var step] ? step : null;
    }

    private static string DelayText(string[] fields) =>
        Value(fields, "delayMs") is null ? string.Empty : " · " + Line("RealizedDelay", Number(fields, "delayMs"));

    private static string Status(string? value) => value switch
        {
            "ON" or "OFF" => value,
            "omitted" or "queued" or "delivered" or "ready" or "captured" or "started" or "cancelled"
                or "used" or "ignored" or "scheduled" or "duplicate" or "rejected" or "unchanged"
                or "sensor" or "encoder" or "sequence" or "input"
                or "FaultApplied" or "FaultReleased" or "FaultConflict"
                or "AnalogApplied" or "AnalogRead" or "AnalogRestored" or "AnalogConflict"
                or "CameraTriggerAccepted" or "CameraTriggerDelivered" or "CameraTriggerIgnored"
                or "ExternalRequest" or "ExternalResponseUsed" or "ExternalResponseIgnored"
                or "SequenceWaitExpired" or "AcquisitionReplaced" or "UnknownLocalRequest"
                or "FrameMismatch" or "ConflictingDuplicate" or "AcquisitionMismatch" or "runClosed" => T("State." + value),
            "RunClosed" => T("State.runClosed"),
            _ => Missing
        };

    private static string? Value(string[] fields, string key)
    {
        var prefix = key + "=";
        return fields.FirstOrDefault(field => field.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
    }

    private static string Number(string[] fields, string key) =>
        double.TryParse(Value(fields, key), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            && double.IsFinite(number) ? number.ToString("0.###", CultureInfo.CurrentCulture) : Missing;

    private static string State(string[] fields, string key) => Value(fields, key) switch
    {
        "ON" => "ON",
        "OFF" => "OFF",
        "true" => T(key == "held" ? "Held" : "Accepted"),
        "false" => T(key == "held" ? "NotHeld" : "NotAccepted"),
        _ => Missing
    };

    private static string Missing => OpenVisionLanguageService.T("RunHistory.Missing");
    private static string Line(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);
    private static string T(string key) => OpenVisionLanguageService.T("Sim.Conditions.Equipment." + key);
}
