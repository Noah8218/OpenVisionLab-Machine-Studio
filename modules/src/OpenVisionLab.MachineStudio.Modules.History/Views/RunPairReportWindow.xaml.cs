using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

public partial class RunPairReportWindow : Window
{
    internal RunPairReportPreview? Preview { get; private set; }

    public RunPairReportWindow()
    {
        InitializeComponent();
        OpenVisionLanguageService.LanguageChanged += LanguageChanged;
        Closed += (_, _) =>
        {
            OpenVisionLanguageService.LanguageChanged -= LanguageChanged;
            Preview = null;
            DataContext = null;
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == System.Windows.Input.Key.Escape) Close();
        };
    }

    internal void SetReport(RunPairReportPreview preview)
    {
        var document = Display(preview);
        Preview = preview;
        DataContext = document;
    }

    private void LanguageChanged(object? sender, EventArgs args)
    {
        if (Preview is { } preview) DataContext = Display(preview);
    }

    private void CloseClicked(object sender, RoutedEventArgs args) => Close();

    private static ViewerDocument Display(RunPairReportPreview preview) =>
        new(new(preview.Report.Compared, preview.ComparedImage, T("RunHistory.ComparisonRun")),
            new(preview.Report.Selected, preview.SelectedImage, T("RunHistory.SelectedRun")));

    private static string T(string key) => OpenVisionLanguageService.T(key);

    private sealed record ViewerDocument(Side Compared, Side Selected);
    private sealed record Fact(string Label, string Value);

    private sealed class Side
    {
        public Side(RunPairSide side, BitmapSource image, string role)
        {
            Role = role;
            Image = image;
            Verdict = Value("disposition", "captureVerdict");
            var original = side.Original;
            ImageCaption = $"{original.Width} × {original.Height} · {original.PixelFormat}";
            bool isHeight = original.Encoding is "float32le" or "c3d-float32le";
            if (isHeight) ImageCaption += " · " + T("RunPairReport.HeightPreview");
            Results =
            [
                new(T("Camera.ResultSource"), WithIdentifier(Value("disposition", "verdictSource"), "builtIn", "Camera.Inspection.Provider.BuiltIn")),
                new(T("RunResult.Products"), Join(Value("disposition", "productVerdict"), Availability("productMatch"))),
                new(T("RunHistory.Exit"), Value("disposition", "exitRoute")),
                new(T("ImgBatch.SweepArea"), Value("disposition", "defectAreaSquareMillimeters", " mm²")),
                new(T("ImgBatch.AreaLabel"), Value("disposition", "measuredAreaLimitMm2", " mm²")),
                new(T("Camera.HeightData"), Nested("disposition", "heightMeasurement", "peakMillimeters", " mm")),
            ];
            Acquisition =
            [
                new(T("CaptureCond.Tab"), Join(Value("acquisition", "conditionName"), Availability("captureContext"))),
                new(T("RunReport.Configured"), Value("acquisition", "totalFeedCount")),
                new(T("RunReport.Feeds"), Value("acquisition", "targetFeedCount")),
                new(T("RunReport.Actual"), Value("acquisition", "actualFeedCount")),
                new(T("Shell.RunSettings.NgRuleLabel"), WithIdentifier(Value("acquisition", "ngSampleRule"), "Every3", "Shell.Run.Dialog.NgEvery3")),
                new(T("RunHistory.FeedKind"), FeedKind()),
                new(T("Camera.Capture.Parameter.Seed"), Nested("acquisition", "numericalInput", "seed")),
                new(T("Camera.Capture.Parameter.Light"), Nested("acquisition", "numericalInput", "light")),
                new(T("Camera.Capture.Parameter.NoiseSigma"), Nested("acquisition", "numericalInput", "noiseSigma")),
                new(T("Camera.Capture.Parameter.Yaw"), Nested("acquisition", "numericalInput", "yaw", " °")),
                new(T("Camera.Capture.Parameter.Tilt"), Nested("acquisition", "numericalInput", "tilt", " °")),
            ];
            Inspection =
            [
                new(T("Camera.Inspection.Provider"), WithIdentifier(Value("inspection", "provider"), "builtIn", "Camera.Inspection.Provider.BuiltIn")),
                new(T("Camera.RecipeVersion"), Join(Value("inspection", "version"), Value("inspection", "confirmedVersion"))),
                new(T("ImgBatch.AreaLabel"), Value("inspection", "maxDefectAreaSquareMillimeters", " mm²")),
                new(T("Camera.Roi.Numeric"), Roi()),
                new(T("Camera.Result"), Availability("inspectionEvidence")),
            ];
            if (isHeight)
            {
                Results =
                [
                    .. Results,
                    new(T("R24.Resolution"), $"{Height("millimetersPerPixelX", " mm/px")} × {Height("millimetersPerPixelY", " mm/px")}"),
                    new(T("Connections.Valid"), Height("validSampleCount")),
                    new(T("S1W.HeightSim.InvalidNote"), Height("invalidSampleCount")),
                ];
                Inspection =
                [
                    .. Inspection,
                    new(T("S1W.HeightSim.Nominal"), Value("inspection", "heightNominalMillimeters", " mm")),
                    new(T("S1W.HeightSim.Tol"), Value("inspection", "heightToleranceMillimeters", " mm")),
                    new(T("S1W.HeightSim.MaxInvalid"), Value("inspection", "maxInvalidRatio")),
                ];
            }

            Details =
            [
                new(T("SupportDiagnostics.Run"), side.RunId),
                new(T("RunHistory.Exit"), Value("disposition", "exitPositionId")),
                new(T("Seq.Insert.Kind.Pusher"), Value("disposition", "pusherId")),
                new(T("CaptureCond.Tab"), Value("acquisition", "conditionId")),
                new(T("Axis.RecipeName"), Join(Value("identity", "recipeName"), Availability("appliedRecipe"))),
                new(T("Camera.SelectedCamera"), side.CameraId),
                new(T("RunHistory.Acquisition"), Join(side.AcquisitionId, side.FrameId ?? Missing)),
                new(T("RunResult.ColProduct"), Value("identity", "productId")),
                new(T("Camera.InputHash"), original.Sha256),
                new(T("Camera.SourcePixelFormat"), ImageCaption),
                new(T("RunHistory.Duration"), Duration()),
                new(T("Shell.Tick"), Value("timing", "captureTick")),
                new(T("History.ProjectId"), side.ProjectId),
            ];

            JsonElement Group(string group) => side.Facts.TryGetValue(group, out var value) ? value : default;
            string Value(string group, string field, string suffix = "") => Text(Child(Group(group), field), suffix);
            string Nested(string group, string column, string field, string suffix = "") => Text(Child(Child(Group(group), column), field), suffix);
            string Height(string field, string suffix = "") => Nested("disposition", "heightMeasurement", field, suffix);

            string FeedKind() => Child(Group("disposition"), "ngSample").ValueKind switch
            {
                JsonValueKind.True => T("RunHistory.FeedKind.Ng"),
                JsonValueKind.False => T("RunHistory.FeedKind.Normal"),
                _ => Missing,
            };

            string Duration()
            {
                var timing = Group("timing");
                var start = Child(timing, "startedSimulationSeconds");
                var end = Child(timing, "endedSimulationSeconds");
                return start.ValueKind == JsonValueKind.Number && end.ValueKind == JsonValueKind.Number
                    && start.TryGetDecimal(out var from) && end.TryGetDecimal(out var to) && to >= from
                    ? (to - from).ToString(CultureInfo.CurrentCulture) : Missing;
            }

            string Roi()
            {
                var roi = Child(Group("inspection"), "roi2D");
                var fields = new[] { "x", "y", "width", "height" }.Select(k => Text(Child(roi, k))).ToArray();
                return fields.Contains(Missing) ? Missing : $"({fields[0]}, {fields[1]}) · {fields[2]} × {fields[3]} px";
            }
            string Availability(string field) => Value("availability", field) switch
            {
                "recorded" => T("RunHistory.Recorded"),
                "ambiguous" => T("RunPairReport.Ambiguous"),
                "unreadable" => T("RunPairReport.Unreadable"),
                _ => Missing,
            };
        }

        public string Role { get; }
        public BitmapSource Image { get; }
        public string Verdict { get; }
        public string ImageCaption { get; }
        public IReadOnlyList<Fact> Results { get; }
        public IReadOnlyList<Fact> Acquisition { get; }
        public IReadOnlyList<Fact> Inspection { get; }
        public IReadOnlyList<Fact> Details { get; }

        private static string Missing => T("RunHistory.Missing");

        private static string WithIdentifier(string value, string identifier, string labelKey) =>
            string.Equals(value, identifier, StringComparison.Ordinal) ? T(labelKey) : value;

        private static string Join(params string[] values)
        {
            var known = values.Where(value => value != Missing).Distinct().ToArray();
            return known.Length == 0 ? Missing : string.Join(" · ", known);
        }

        private static JsonElement Child(JsonElement value, string field) =>
            value.ValueKind == JsonValueKind.Object && value.TryGetProperty(field, out var child) ? child : default;

        private static string Text(JsonElement value, string suffix = "") => value.ValueKind switch
        {
            JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!,
            JsonValueKind.Number when value.TryGetDecimal(out var number) => number.ToString(CultureInfo.CurrentCulture) + suffix,
            JsonValueKind.True => T("Equipment.On"),
            JsonValueKind.False => T("Equipment.Off"),
            _ => Missing,
        };
    }
}
