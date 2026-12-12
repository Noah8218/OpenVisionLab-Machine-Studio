using System.Collections;
using System.Windows;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>토큰을 소유하는 층(층 구조 설계 2026-12-05, 1.1절).</summary>
internal enum OvlTokenLayer
{
    /// <summary>L0 기본 값: Metrics · Icons · Motion. 바뀌지 않는다.</summary>
    Base,
    /// <summary>L1 모드 기본: Light · Dark 파일. 룩이 바꾸지 않는 색.</summary>
    Mode,
    /// <summary>L2 룩 파일.</summary>
    Look,
    /// <summary>L3 밀도 파일.</summary>
    Density,
    /// <summary>L4 글꼴: Typography(Pretendard 담당).</summary>
    Typography,
    /// <summary>L5 팔레트: 기본값은 모드 파일에 있고 다른 팔레트가 덮는다.</summary>
    Palette,
}

/// <summary>
/// 역할: 키 → 소유 층 표. 파일에 실제로 적힌 키로 만든다(이름 규칙을 따로 적어 두지 않는다). 두 파일이 같은 키를 정의하면 예외다.
///   예외는 팔레트 키 17개(+ 튜토리얼 펄스 색)뿐이다: 기본값이 모드 파일(펄스는 Motion)에 있고 소유는 팔레트 층이다.
/// 시험(TokenOwnershipTests)과 진단이 쓴다. 적용 사전을 만들 때의 중복 검사는 OvlTokenComposer.Collect가 같은 규칙으로 한다.
/// </summary>
internal static class OvlTokenOwnership
{
    private const string Base = "pack://application:,,,/OpenVisionLab.Wpf.Theme;component/Theme/OpenVisionLab/";

    internal static IReadOnlyList<Uri> BaseSources { get; } = new[]
    {
        new Uri(Base + "OpenVisionLab.Metrics.xaml"), new Uri(Base + "OpenVisionLab.Icons.xaml"), new Uri(Base + "OpenVisionLab.Motion.xaml"),
    };

    internal const string PulseColorKey = "Ovl.Motion.s6Pulse.Color";

    /// <summary>팔레트가 소유하는 키(Ovl.Color.&lt;토큰&gt; · Ovl.&lt;토큰&gt; 짝과 튜토리얼 펄스 색).</summary>
    internal static ISet<string> PaletteKeys(OvlThemeMode mode)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal) { PulseColorKey };
        foreach (var (token, _) in OvlPalette.TokenMap(mode))
        {
            keys.Add(OvlTokenComposer.ColorPrefix + token);
            keys.Add("Ovl." + token);
        }

        return keys;
    }

    /// <summary>모든 층의 키 → 층. look이 null이면 기본 룩이다. 두 파일이 같은 키를 정의하면 InvalidOperationException.</summary>
    internal static IReadOnlyDictionary<string, OvlTokenLayer> Build(OvlThemeMode mode, OvlLook? look = null)
    {
        look ??= OvlLooks.Default;
        var palette = PaletteKeys(mode);
        var table = new Dictionary<string, OvlTokenLayer>(StringComparer.Ordinal);
        var sources = new Dictionary<string, Uri>(StringComparer.Ordinal);
        void Add(Uri source, OvlTokenLayer layer)
        {
            foreach (DictionaryEntry entry in OvlTokenComposer.Load(source))
            {
                if (entry.Key is not string key) continue;
                if (sources.TryGetValue(key, out var first))
                    throw new InvalidOperationException($"Token '{key}' is defined by both {first} and {source}.");
                sources[key] = source;
                table[key] = palette.Contains(key) ? OvlTokenLayer.Palette : layer;
            }
        }

        foreach (var source in BaseSources) Add(source, OvlTokenLayer.Base);
        Add(OvlTokenComposer.ModeSource(mode), OvlTokenLayer.Mode);
        Add(look.Source, OvlTokenLayer.Look);
        Add(OvlTokenComposer.DensitySource, OvlTokenLayer.Density);
        Add(OvlTokenComposer.TypographySource, OvlTokenLayer.Typography);
        return table;
    }
}
