using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 카메라 설정 문제 한 건. 화면에는 <see cref="Short"/>(짧은 이름)과 <see cref="Detail"/>(원인 · 고칠 방법)을 보인다.
/// <see cref="Group"/>은 장비 속성 열의 묶음("judge" 판정 · "place" 위치), <see cref="FieldId"/>는 원인이 되는 칸(장비 속성 칸 ID와 같은 이름),
/// <see cref="Fixes"/>는 그 칸에 넣을 고치기 제안이다.
/// </summary>
public sealed record CameraSetupProblem(string CameraId, string CameraText, string Key, string Short, string Detail)
{
    public string Group { get; init; } = string.Empty;
    public string FieldId { get; init; } = string.Empty;
    public IReadOnlyList<CameraProblemFix> Fixes { get; init; } = [];
}

/// <summary>
/// 시안 v24 E18 · E19 고치기 단추 하나. 누르면 <see cref="Values"/>(장비 속성 칸 ID → 값)를 초안에 넣고 <see cref="FocusFieldId"/> 칸을 강조한다.
/// 바로 적용하지 않는다. <see cref="ChangesRequirement"/>가 참이면 구성은 두고 검출 요구를 낮추는 제안이다.
/// </summary>
public sealed record CameraProblemFix(string CameraId, string Label, string Note, IReadOnlyDictionary<string, string> Values, string FocusFieldId, bool ChangesRequirement = false);

/// <summary>
/// 시안 v24(8차 · v26) 카메라 문제 규칙(camProblems). <see cref="For"/>는 적용된 값 기준, <see cref="Evaluate"/>는 장비 속성 초안을 덮어 본 값 기준이다.
/// 3단계 카메라 선택 옆 표시와 활동 막대 · 상태 줄의 [문제 목록]이 같이 쓴다.
/// <list type="bullet">
/// <item>area: 2D 불량 기준 면적이 9픽셀 환산 면적보다 작다(이 분해능에서 잡기 어렵다). 고치기: 해상도 · 시야(검출 기준 유지) 또는 불량 기준(요구 변경).</item>
/// <item>cover: 촬영 위치가 둘 이상인데 촬영 간격이 시야 가로보다 넓어 촬영 사이가 찍히지 않는다. 고치기: 촬영 간격 = 시야 가로.</item>
/// </list>
/// 시안의 "시야가 제품보다 좁음" · "고정 이미지 입력" 규칙과 고치기 단추의 "제품보다 좁아짐" 표시는 제품 길이 · 입력 원본 종류를 같은 뜻으로 읽을 경로가 아직 없어 넣지 않았다.
/// 해상도 제안은 장비 속성 칸이 받는 범위(16~4096 px) 안만 낸다.
/// </summary>
public static class CameraSetupProblems
{
    /// <summary>장비 속성 칸 해상도 범위(LayoutComponentEditorViewModel의 resW · resH 칸과 같다).</summary>
    internal const int MinResolution = 16, MaxResolution = 4096;
    /// <summary>장비 속성 칸 시야 범위(fovW · fovH 칸과 같다).</summary>
    internal const double MinFieldOfView = 10, MaxFieldOfView = 2000;
    /// <summary>합성 영상의 제품 크기 40 × 24 mm(NumericalCameraInput의 |u| ≤ 20, |v| ≤ 12). 가로가 영상 X 방향이다.</summary>
    internal const double SyntheticProductWidthMm = 40, SyntheticProductHeightMm = 24;

    public static IReadOnlyList<CameraSetupProblem> For(MachineProjectDocument project, DeviceDefinition device) => Evaluate(project, device, null);

    /// <param name="draft">장비 속성 초안(칸 ID → 글). null이면 적용된 값만 본다. 쓰는 칸: fovW · fovH · resW · resH · inspArea · shots · pitchX.</param>
    public static IReadOnlyList<CameraSetupProblem> Evaluate(MachineProjectDocument project, DeviceDefinition device, IReadOnlyDictionary<string, string>? draft)
    {
        if (device.Camera is not { } camera) return [];
        // 영상 입력이 하나도 없는 카메라(라벨 판독기처럼 판정 결과만 흉내 내는 자리표시 카메라)는 내장 영상 판정을 하지 않는다.
        // 기본 해상도로 계산한 분해능 · 촬영 지점 문제를 띄우면 사용자가 고칠 수 없는 경고가 된다.
        if (camera.NumericalInput is null && camera.SingleImageSource is null && string.IsNullOrEmpty(camera.ImageSetId)
            && camera.Generator is null && camera.ImageJudgment is null && draft is null) return [];
        var cameraText = ScreenNames.Device(project, device.Id);
        var input = Inputs.Read(camera, draft);
        var problems = new List<CameraSetupProblem>();
        if (!input.Is3D)
        {
            var minimum = 9 * (input.FovW / input.ResW) * (input.FovH / input.ResH);
            if (double.IsFinite(minimum) && input.Area < minimum - 1e-9)
                problems.Add(new(device.Id, cameraText, "area", T("Vision.Problem.AreaShort"),
                    string.Format(CultureInfo.CurrentCulture, T("Vision.Problem.Area"), Num(input.Area), Num(Math.Round(minimum, 2))))
                {
                    Group = "judge", FieldId = "inspArea", Fixes = AreaFixes(device.Id, input, minimum)
                });
        }
        // 합성 2D 내장 판정 가능 조건(NumericalCameraInput.MinMeasurablePixels 설명)을 시야 · 해상도 · 불량 기준으로 미리 계산해 시야 칸에서 알린다.
        // 제품(40 × 24 mm)을 회전 없이 가운데에 둔 추정이다. 측정 영역 = 제품 픽셀 가로세로에서 안쪽 여백(양쪽 3 px)을 뺀 넓이.
        // 라인스캔의 실제 영상 가로(스캔 길이)는 여기서 읽지 않는다.
        if (!input.Is3D && camera.NumericalInput is { InputKind: NumericalCameraInputKind.Image2D }
            && (camera.Inspection?.Provider ?? CameraInspectionProvider.BuiltIn) == CameraInspectionProvider.BuiltIn)
        {
            double pixelW = input.FovW / input.ResW, pixelH = input.FovH / input.ResH;
            int margin = 2 * OpenVisionLab.Machine.Vision.Contracts.Gray8AreaJudge.InnerMarginPixels;
            int sideW = (int)Math.Floor(SyntheticProductWidthMm / pixelW) - margin, sideH = (int)Math.Floor(SyntheticProductHeightMm / pixelH) - margin;
            int measurable = Math.Max(0, sideW) * Math.Max(0, sideH);
            int required = Math.Max(OpenVisionLab.Machine.Simulation.Camera.NumericalCameraInput.MinMeasurablePixels, (int)Math.Ceiling(input.Area / (pixelW * pixelH) - 1e-9));
            bool fills = input.Spots != 6 && (input.FovW <= SyntheticProductWidthMm || input.FovH <= SyntheticProductHeightMm);
            bool tooFew = sideW < OpenVisionLab.Machine.Simulation.Camera.NumericalCameraInput.MinMeasurableSidePixels
                || sideH < OpenVisionLab.Machine.Simulation.Camera.NumericalCameraInput.MinMeasurableSidePixels || measurable < required;
            if (double.IsFinite(pixelW * pixelH) && (fills || tooFew))
                problems.Add(new(device.Id, cameraText, "coverage", T(fills ? "Vision.Problem.CoverageLargeShort" : "Vision.Problem.CoverageSmallShort"),
                    fills
                        ? string.Format(CultureInfo.CurrentCulture, T("Vision.Problem.CoverageLarge"), Num(input.FovW), Num(input.FovH))
                        : string.Format(CultureInfo.CurrentCulture, T("Vision.Problem.CoverageSmall"), Num(input.FovW), Num(input.FovH),
                            Int((int)input.ResW), Int((int)input.ResH), measurable.ToString("N0", CultureInfo.CurrentCulture), required.ToString("N0", CultureInfo.CurrentCulture)))
                {
                    Group = "place", FieldId = "fovW"
                });
        }
        if (input.Spots > 1 && input.PitchX is { } pitch && pitch > input.FovW + 1e-9)
            problems.Add(new(device.Id, cameraText, "cover", T("Vision.Problem.GapShort"),
                string.Format(CultureInfo.CurrentCulture, T("Vision.Problem.Gap"), Num(pitch), Num(input.FovW), Num(Math.Round(pitch - input.FovW, 1))))
            {
                Group = "place", FieldId = "pitchX", Fixes = CoverFixes(device.Id, input)
            });
        if (input.Spots == 6 && input.PitchY is { } pitchY && pitchY > input.FovH + 1e-9)
            problems.Add(new(device.Id, cameraText, "coverY", T("Vision.Problem.GapShort"),
                string.Format(CultureInfo.CurrentCulture, T("Vision.Problem.GapY"), Num(pitchY), Num(input.FovH), Num(Math.Round(pitchY - input.FovH, 1))))
            { Group = "place", FieldId = "pitchY" });
        return problems;
    }

    public static IReadOnlyList<CameraSetupProblem> ForProject(MachineProjectDocument project) =>
        project.Devices.Where(device => device.Kind == DeviceKind.Camera).SelectMany(device => For(project, device)).ToArray();

    /// <summary>
    /// 시안 fixes(area): 목표 분해능 need = √(불량 기준 ÷ 9). 해상도 = ⌈시야 ÷ need⌉(칸 범위 안일 때만), 시야 = ⌊해상도 × need⌋(0.1 mm),
    /// 요구 변경 = 9픽셀 환산 면적을 0.1 mm² 올림. 앞 둘은 검출 기준을 유지하고, 마지막은 더 작은 결함을 찾지 않게 된다.
    /// </summary>
    internal static IReadOnlyList<CameraProblemFix> AreaFixes(string cameraId, Inputs input, double minimum)
    {
        var fixes = new List<CameraProblemFix>();
        if (input.Area > 0)
        {
            var need = Math.Sqrt(input.Area / 9);
            var resW = (int)Math.Ceiling(input.FovW / need - 1e-9);
            var resH = (int)Math.Ceiling(input.FovH / need - 1e-9);
            if (resW is >= MinResolution and <= MaxResolution && resH is >= MinResolution and <= MaxResolution)
                fixes.Add(new(cameraId, string.Format(CultureInfo.CurrentCulture, T("V26B.FixResolution"), resW, resH), T("V26B.FixKeepLimit"),
                    new Dictionary<string, string> { ["resW"] = Int(resW), ["resH"] = Int(resH) }, "resW"));
            else
                fixes.Add(new(cameraId, string.Empty, T("V26B.FixResolutionOut"), new Dictionary<string, string>(), "resW"));
            var fovW = Math.Floor(input.ResW * need * 10) / 10;
            var fovH = Math.Floor(input.ResH * need * 10) / 10;
            if (fovW >= MinFieldOfView && fovH >= MinFieldOfView)
                fixes.Add(new(cameraId, string.Format(CultureInfo.CurrentCulture, T("V26B.FixFov"), Num(fovW), Num(fovH)), T("V26B.FixKeepLimit"),
                    new Dictionary<string, string> { ["fovW"] = Inv(fovW), ["fovH"] = Inv(fovH) }, "fovW"));
        }
        var up = Math.Ceiling(minimum * 10) / 10;
        fixes.Add(new(cameraId, string.Format(CultureInfo.CurrentCulture, T("V26B.FixArea"), Num(up)), T("V26B.FixChangeRequirement"),
            new Dictionary<string, string> { ["inspArea"] = Inv(up) }, "inspArea", ChangesRequirement: true));
        return fixes.Where(fix => fix.Label.Length > 0 || fix.Note.Length > 0).ToArray();
    }

    /// <summary>시안 fixes(cover): 촬영 간격을 시야 가로(내림, mm)와 같게 해 촬영 사이 빈틈을 없앤다.</summary>
    internal static IReadOnlyList<CameraProblemFix> CoverFixes(string cameraId, Inputs input)
    {
        var pitch = Math.Floor(input.FovW);
        return [new(cameraId, string.Format(CultureInfo.CurrentCulture, T("V26B.FixPitch"), Num(pitch)), T("V26B.FixPitchNote"),
            new Dictionary<string, string> { ["pitchX"] = Inv(pitch) }, "pitchX")];
    }

    /// <summary>문제 판정에 쓰는 값. 적용된 카메라 값에 초안(있으면)을 덮는다. 해상도 · 시야 기본값은 CameraJudgeRuleViewModel.PixelSizeMm과 같다.</summary>
    internal readonly record struct Inputs(double FovW, double FovH, double ResW, double ResH, double Area, bool Is3D, int Spots, double? PitchX, double? PitchY = null)
    {
        internal static Inputs Read(VirtualCameraDefinition camera, IReadOnlyDictionary<string, string>? draft)
        {
            var geometry = camera.Geometry;
            var fov = camera.NumericalInput?.FieldOfView ?? 120;
            double Pick(string id, double applied) => draft is not null && draft.TryGetValue(id, out var text) && TryNumber(text, out var value) ? value : applied;
            var spots = (int)Pick("shots", camera.CaptureSpotCount);
            double? pitch = camera.CaptureSpotPitchX;
            if (draft is not null && draft.TryGetValue("pitchX", out var pitchText) && TryNumber(pitchText, out var draftPitch)) pitch = draftPitch;
            double? pitchY = camera.CaptureSpotPitchY;
            if (draft is not null && draft.TryGetValue("pitchY", out var pitchYText) && TryNumber(pitchYText, out var draftPitchY)) pitchY = draftPitchY;
            return new(
                Pick("fovW", geometry?.FieldOfViewWidth ?? fov),
                Pick("fovH", geometry?.FieldOfViewHeight ?? fov),
                Math.Max(1, Pick("resW", geometry?.ResolutionWidth ?? camera.SingleImageSource?.Width ?? 128)),
                Math.Max(1, Pick("resH", geometry?.ResolutionHeight ?? camera.SingleImageSource?.Height ?? 128)),
                Pick("inspArea", camera.ImageJudgment?.MaxDefectAreaSquareMillimeters ?? CameraJudgeRuleViewModel.DefaultAreaMm2),
                camera.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D,
                spots is 2 or 4 or 6 or 9 ? spots : 1,
                pitch, pitchY);
        }

        private static bool TryNumber(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private static string T(string key) => OpenVisionLanguageService.T(key);
    private static string Num(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    /// <summary>장비 속성 칸에 넣을 값 글. 칸은 현재 문화권으로 읽는다(LayoutComponentEditorViewModel 설정 칸 검증).</summary>
    private static string Inv(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
    private static string Int(int value) => value.ToString(CultureInfo.CurrentCulture);
}
