using System.IO;
using System.Globalization;
using OpenVisionLab.Machine.Core.Sequences;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>A self-contained local copy of one archived run. No access to a live recipe or source image paths.</summary>
internal static class RunHtmlReport
{
    internal sealed record Comparison(string Summary, string Repeated, string Difference);

    internal static void Save(string path, MachineRunRecord run, int number, CancellationToken token, Comparison? comparison = null)
    {
        if (!string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("HtmlOnly"));
        var destination = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var writer = new StreamWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(false)))
                Write(writer, run, number, token, comparison);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string T(string key) => OpenVisionLanguageService.T("RunReport." + key);
    private static string E(string? text) => WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(text) ? "—" : text);

    internal static void Write(TextWriter writer, MachineRunRecord run, int number, CancellationToken token, Comparison? comparison = null)
    {
        var project = RunHistoryViewModel.LoadAppliedRecipe(run.AppliedRecipeJson);
        if (project?.Id != run.RecipeId) project = null;
        string Seconds(double seconds) => double.IsFinite(seconds) && seconds >= 0 ? $"{seconds:0.###} s" : "—";
        void Heading(string key) => writer.WriteLine($"<h2>{E(T(key))}</h2>");
        void Row(params string?[] cells)
        {
            writer.Write("<tr>");
            foreach (var cell in cells) writer.Write($"<td>{E(cell)}</td>");
            writer.WriteLine("</tr>");
        }

        token.ThrowIfCancellationRequested();
        writer.WriteLine("<!doctype html><html lang=\"" + (OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? "en" : "ko") +
            "\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data:; style-src 'unsafe-inline'\">");
        writer.WriteLine($"<title>{E(T("Title"))} · {E(run.RecipeName)}</title>");
        writer.WriteLine("<style>body{font:15px/1.55 'Segoe UI',sans-serif;max-width:960px;margin:3% auto;padding:0 20px;color:#192f3b;overflow-wrap:anywhere}h2{font-size:18px;color:#10675c;margin-top:26px}table{width:100%;border-collapse:collapse}tr:first-child{font-weight:600;background:#e4f1ef}td{border-bottom:1px solid #c9d4d7;padding:6px}figure,tr{break-inside:avoid}figure{margin:18px 0}img{max-width:100%;max-height:380px}figcaption{font-weight:600}</style><body>");
        writer.WriteLine($"<h1>{E(run.RecipeName)}</h1><p>{E(ScreenNames.RunAt(number, run.StartedAtUtc))} · {E(OpenVisionLanguageService.T("RunHistory." + run.Outcome))} · {Seconds(run.EndedSimulationSeconds - run.StartedSimulationSeconds)}</p>");
        void Summary(string title, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            writer.WriteLine($"<h2>{E(title)}</h2><div style=\"white-space:pre-wrap\">{E(text)}</div>");
        }
        Summary(OpenVisionLanguageService.T("RunHistory.Cycle.Header"), RunCycleBreakdown.Describe(run, project));
        if (comparison is not null)
        {
            Summary(OpenVisionLanguageService.T("RunHistory.Route.First"), comparison.Difference);
            Summary(T("Production"), comparison.Summary);
            Summary(T("Repeated"), comparison.Repeated);
        }
        Heading("Settings");
        writer.Write("<table>");
        Row(T("Configured"), T("Feeds"), T("Actual"), T("Clock"), T("Count"));
        Row(project?.MaterialFlow.TotalFeedCount?.ToString(), run.TargetFeedCount?.ToString(), run.ActualFeedCount?.ToString(), Speed(run.RuntimeSettingsJson), run.Captures.Count.ToString());
        writer.WriteLine("</table>");
        if (project is not null)
        {
            foreach (var device in project.Devices)
            {
                string? detail = device switch
                {
                    { Conveyor: { } belt } => $"{belt.SpeedUnitsPerSecond:0.###} mm/s",
                    { Sensor: { } sensor } => $"ON {sensor.OnDelayMilliseconds} ms · OFF {sensor.OffDelayMilliseconds} ms",
                    _ => null
                };
                if (detail is not null) writer.WriteLine($"<div>{E(ScreenNames.Device(project, device.Id))} · {E(detail)}</div>");
            }
        }
        string? Target(string? sequenceId, string? stepId)
        {
            if (project is null || project.Sequences.FirstOrDefault(s => s.Id == sequenceId)?.Steps
                .FirstOrDefault(s => s.Id == stepId) is not { } definition) return null;
            var value = definition.Parameter?.Trim();
            if (definition.Action is SequenceStepAction.WaitSignal or SequenceStepAction.SetSignal)
            {
                var signal = ScreenNames.Signal(project, definition.TargetId);
                bool? on = bool.TryParse(value, out var state) ? state : value switch { "1" => true, "0" => false, _ => null };
                return on is null ? signal : $"{signal} · {(on.Value ? "ON" : "OFF")}";
            }
            if (definition.Action == SequenceStepAction.TriggerCamera) return ScreenNames.Device(project, definition.TargetId);
            if (definition.Action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone &&
                project.Axes.FirstOrDefault(item => item.Id == definition.TargetId) is { } axis)
            {
                var name = ScreenNames.AxisName(project, axis.Id);
                name = ScreenNames.AxisFactoryName(name) ?? name;
                if (string.IsNullOrWhiteSpace(name) || name == axis.Id) return null;
                if (definition.Action == SequenceStepAction.MoveAxis &&
                    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var goal) && double.IsFinite(goal))
                    return $"{name} · {goal:G} {axis.Unit}".TrimEnd();
                return name;
            }
            return null;
        }

        Heading("Sequence");
        writer.Write("<table>");
        Row(T("Unit"), T("Step"), T("Target"), T("End"));
        foreach (var step in run.Steps ?? [])
        {
            token.ThrowIfCancellationRequested();
            Row(ScreenNames.Sequence(project, step.SequenceId), ScreenNames.Step(project, step.SequenceId, step.StepId),
                Target(step.SequenceId, step.StepId), Seconds(step.EndSeconds - run.StartedSimulationSeconds));
        }
        if (run.FaultStepId is { } fault)
            Row(ScreenNames.Sequence(project, run.FaultSequenceId), ScreenNames.Step(project, run.FaultSequenceId, fault), Target(run.FaultSequenceId, fault), T("Stopped"));
        writer.WriteLine("</table>");
        if (run.Steps is not { Count: > 0 }) writer.WriteLine($"<p>{E(T("Missing"))}</p>");
        Heading("Products");
        writer.Write("<table>");
        Row(T("Product"), T("Verdict"), T("Exit"));
        foreach (var product in run.Products)
            Row(ScreenNames.Product(run, product.Id, number, project), product.Verdict,
                product.ExitRoute is null ? null : RunResultSummaryViewModel.ExitRouteText(product.ExitRoute));
        writer.WriteLine("</table>");
        Heading("Images");
        writer.WriteLine($"<p>{E(T("Preview"))}</p>");
        int index = 0;
        foreach (var capture in run.Captures)
        {
            token.ThrowIfCancellationRequested();
            var format = capture.PixelFormat switch
            {
                "Gray8" => T("Gray"),
                "HeightMapFloat32LE" => T("Height"),
                _ => null
            };
            writer.WriteLine($"<figure><figcaption>{++index}. {E(ScreenNames.Device(project, capture.CameraId))} · {E(ScreenNames.Product(run, capture.ProductId, number, project))} · {E(format)} · {E(capture.Verdict)}</figcaption>");
            if (capture.SequenceLocation is { } step)
                writer.WriteLine($"<div>{E(ScreenNames.Step(project, step.SequenceId, step.StepId))}</div>");
            if (CaptureImages.CreateForResult(capture) is { } image)
            {
                using var png = new MemoryStream();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                encoder.Save(png);
                writer.Write($"<img alt=\"{E(T("Images"))} {index}\" src=\"data:image/png;base64,");
                writer.Write(Convert.ToBase64String(png.GetBuffer(), 0, checked((int)png.Length)));
                writer.WriteLine("\">");
            }
            else writer.WriteLine($"<p>{E(T("Missing"))}</p>");
            writer.WriteLine("</figure>");
        }
        if (index == 0) writer.WriteLine($"<p>{E(OpenVisionLanguageService.T("RunHistory.NoCaptures"))}</p>");
        writer.WriteLine("</body></html>");
    }

    private static string Speed(string? settings)
    {
        if (string.IsNullOrWhiteSpace(settings)) return "—";
        try
        {
            using var doc = JsonDocument.Parse(settings);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("TimeScale", out var speed)
                && speed.ValueKind == JsonValueKind.Number && speed.TryGetDouble(out double value) && double.IsFinite(value)) return $"×{value:0.###}";
        }
        catch (JsonException) { }
        return "—";
    }
}
