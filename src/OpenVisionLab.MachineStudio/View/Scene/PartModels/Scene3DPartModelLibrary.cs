using System.Collections.Concurrent;
using System.IO;
using OpenVisionLab.Logging;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 역할: 모양이 고정된 부품의 Blender 모델(프로그램에 포함한 .glb)을 한 번 읽어 두고, 길이가 바뀌는 부품 세부에 쓰는 코드 단위 도형(상자 · Y축 롤러)을 둔다.
/// 흐름: Scene3DModelBuilder가 Get(키)으로 모델을 받아 인스턴스를 놓는다. 모델이 없거나 읽지 못하면 null이고, 부르는 쪽은 지금 코드 모델(상자 · 원기둥)을 그대로 그린다.
/// 상태: 키별 결과(실패는 null)를 프로세스 동안 보관한다. Enabled가 false면 모든 모델과 코드 세부를 끄고 예전 코드 모델만 그린다.
/// 원본: tools\blender\*.py(Blender 5.3, --background)가 src\OpenVisionLab.MachineStudio\Assets\Parts\*.glb를 만들고, 그 파일이 리소스 "Parts.〈키〉.glb"로 들어간다.
/// 개발 중 확인용으로 OPENVISIONLAB_SCENE_PART_MODEL_DIR 폴더의 〈키〉.glb를 먼저 읽고, OPENVISIONLAB_SCENE_PART_MODELS=0이면 모두 끈다.
/// </summary>
internal static class Scene3DPartModelLibrary
{
    /// <summary>프로그램에 포함한 부품 모델 키(파일 이름과 같다).</summary>
    public static IReadOnlyList<string> Keys { get; } =
    [
        "camera-2d", "camera-3d", "camera-line", "camera-side", "camera-bottom",
        "light", "tower-lamp", "tower-lamp-1", "tower-lamp-2", "tower-lamp-4",
        "sensor-photo", "sensor-prox", "sensor-fiber",
        "cylinder-pusher", "cylinder-plate", "cylinder-stopper", "cylinder-clamp", "cylinder-gripper", "cylinder-vacuum",
        "robot-gripper", "robot-vacuum"
    ];

    /// <summary>경광등 단 수별 모델 키. 모델이 있는 단 수(1 · 2 · 3 · 4)만 돌려주고, 나머지는 null(코드 모델)이다.</summary>
    public static string? TowerLampKey(int tiers) => tiers switch { 3 => "tower-lamp", 1 or 2 or 4 => "tower-lamp-" + tiers, _ => null };

    /// <summary>코드 세부용 단위 상자(-0.5..0.5, 평면 음영). 인스턴스 배율이 크기다.</summary>
    public static Scene3DMeshAsset UnitBox { get; } = CreateUnitBox();

    /// <summary>코드 세부용 Y축 단위 원기둥(지름 1, 길이 1, 20각, 평면 음영). 컨베이어 드럼 · 롤러 · 축받이 마개에 쓴다.</summary>
    public static Scene3DMeshAsset UnitRollerY { get; } = CreateUnitRoller();

    /// <summary>부품 하나의 삼각형 상한. 넘는 파일은 읽지 않고 코드 모델로 돌아간다.</summary>
    public const int TriangleBudget = 2000;

    private static readonly ConcurrentDictionary<string, Scene3DMeshAsset?> Cache = new(StringComparer.Ordinal);

    public static bool Enabled { get; set; } = Environment.GetEnvironmentVariable("OPENVISIONLAB_SCENE_PART_MODELS") != "0";

    public static string? OverrideFolder { get; } = Environment.GetEnvironmentVariable("OPENVISIONLAB_SCENE_PART_MODEL_DIR") is { Length: > 0 } folder ? folder : null;

    public static Scene3DMeshAsset? Get(string key) => Enabled ? Cache.GetOrAdd(key, Load) : null;

    // Only these opt-in visual profiles are accepted. Never use recipe text as a file path.
    internal static string? FixedJigKey(MachineUnitDefinition? unit)
    {
        if (unit?.FixedJigEnabled != true || unit.ExtensionData is null ||
            !unit.ExtensionData.TryGetValue("ovl.fixturePreview", out var profile) ||
            profile.ValueKind != System.Text.Json.JsonValueKind.String) return null;
        return profile.GetString() switch
        {
            "housing" => "fixture-housing",
            "panel" => "fixture-panel",
            "battery-tab" => "fixture-battery-tab",
            _ => null
        };
    }

    /// <summary>리소스(또는 확인용 폴더)의 .glb 바이트. 없으면 null이다.</summary>
    internal static byte[]? ReadBytes(string key)
    {
        if (OverrideFolder is { } folder && File.Exists(Path.Combine(folder, key + ".glb"))) return File.ReadAllBytes(Path.Combine(folder, key + ".glb"));
        using var stream = typeof(Scene3DPartModelLibrary).Assembly.GetManifestResourceStream("Parts." + key + ".glb");
        if (stream is null) return null;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>바이트를 모델로 읽는다. 형식 오류 · 삼각형 상한 초과면 기록을 남기고 null이다(부르는 쪽은 코드 모델을 그린다).</summary>
    internal static Scene3DMeshAsset? TryRead(string key, byte[]? bytes)
    {
        try
        {
            if (bytes is null)
            {
                new ConsoleLogger().Log($"[Scene3D] part model {key} is not in the program; the code model is drawn instead.");
                return null;
            }

            var asset = Scene3DGlbReader.Read(key, bytes);
            if (asset.TriangleCount > TriangleBudget) throw new InvalidDataException($"{asset.TriangleCount} triangles > {TriangleBudget}");
            return asset;
        }
        catch (Exception error)
        {
            new ConsoleLogger().Log($"[Scene3D] part model {key} not loaded ({error.Message}); the code model is drawn instead.");
            return null;
        }
    }

    private static Scene3DMeshAsset? Load(string key)
    {
        byte[]? bytes;
        try
        {
            bytes = ReadBytes(key);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            new ConsoleLogger().Log($"[Scene3D] part model {key} could not be read ({error.Message}); the code model is drawn instead.");
            return null;
        }

        if (bytes is null && !Keys.Contains(key)) return null; // Optional preview geometry has a procedural fallback.
        return TryRead(key, bytes);
    }

    private static Scene3DMeshAsset CreateUnitBox()
    {
        var vertices = new List<float>();
        var indices = new List<uint>();
        // 면마다 바깥 법선과 네 모서리(바깥에서 보아 반시계).
        (float[] Normal, float[][] Corners)[] faces =
        [
            ([0, 0, 1], [[-.5f, -.5f, .5f], [.5f, -.5f, .5f], [.5f, .5f, .5f], [-.5f, .5f, .5f]]),
            ([0, 0, -1], [[-.5f, .5f, -.5f], [.5f, .5f, -.5f], [.5f, -.5f, -.5f], [-.5f, -.5f, -.5f]]),
            ([1, 0, 0], [[.5f, -.5f, -.5f], [.5f, .5f, -.5f], [.5f, .5f, .5f], [.5f, -.5f, .5f]]),
            ([-1, 0, 0], [[-.5f, .5f, -.5f], [-.5f, -.5f, -.5f], [-.5f, -.5f, .5f], [-.5f, .5f, .5f]]),
            ([0, 1, 0], [[.5f, .5f, -.5f], [-.5f, .5f, -.5f], [-.5f, .5f, .5f], [.5f, .5f, .5f]]),
            ([0, -1, 0], [[-.5f, -.5f, -.5f], [.5f, -.5f, -.5f], [.5f, -.5f, .5f], [-.5f, -.5f, .5f]])
        ];
        foreach (var (normal, corners) in faces)
        {
            var start = (uint)(vertices.Count / 6);
            foreach (var corner in corners) vertices.AddRange([corner[0], corner[1], corner[2], normal[0], normal[1], normal[2]]);
            indices.AddRange([start, start + 1, start + 2, start, start + 2, start + 3]);
        }

        return Code("code:box", vertices, indices);
    }

    private static Scene3DMeshAsset CreateUnitRoller()
    {
        const int sides = 20;
        var vertices = new List<float>();
        var indices = new List<uint>();
        for (var side = 0; side < sides; side++)
        {
            double a0 = 2 * Math.PI * side / sides, a1 = 2 * Math.PI * (side + 1) / sides, mid = (a0 + a1) / 2;
            float x0 = (float)(Math.Cos(a0) * .5), z0 = (float)(Math.Sin(a0) * .5), x1 = (float)(Math.Cos(a1) * .5), z1 = (float)(Math.Sin(a1) * .5);
            float nx = (float)Math.Cos(mid), nz = (float)Math.Sin(mid);
            var start = (uint)(vertices.Count / 6);
            vertices.AddRange([x0, -.5f, z0, nx, 0, nz, x1, -.5f, z1, nx, 0, nz, x1, .5f, z1, nx, 0, nz, x0, .5f, z0, nx, 0, nz]);
            indices.AddRange([start, start + 2, start + 1, start, start + 3, start + 2]);
        }

        foreach (var y in new[] { -.5f, .5f })
        {
            var center = (uint)(vertices.Count / 6);
            vertices.AddRange([0, y, 0, 0, Math.Sign(y), 0]);
            for (var side = 0; side <= sides; side++)
            {
                var angle = 2 * Math.PI * side / sides;
                vertices.AddRange([(float)(Math.Cos(angle) * .5), y, (float)(Math.Sin(angle) * .5), 0, Math.Sign(y), 0]);
            }

            for (uint side = 0; side < sides; side++)
                indices.AddRange(y > 0 ? [center, center + 1 + side, center + 2 + side] : [center, center + 2 + side, center + 1 + side]);
        }

        return Code("code:roller-y", vertices, indices);
    }

    private static Scene3DMeshAsset Code(string key, List<float> vertices, List<uint> indices) => new()
    {
        Key = key,
        Nodes = [new Scene3DMeshNode(key, -1, Scene3DNodeMotion.None, System.Numerics.Vector3.UnitX, System.Numerics.Vector3.Zero, null, 0)],
        Primitives = [new Scene3DMeshPrimitive(0, "ovl.body", 0, indices.Count)],
        Vertices = vertices.ToArray(),
        Indices = indices.ToArray()
    };
}
