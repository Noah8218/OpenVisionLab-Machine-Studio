using System.Collections;
using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 모드(Light/Dark) · 룩 · 밀도 · 팔레트를 토큰 한 벌(적용 사전)로 합친다. 층 구조 설계(2026-12-05) 3.3절의 순서다.
/// 흐름: 1) 모드 기본 파일 → 2) 룩 파일(Dark이면 룩의 어두운 색 짝 파일이 색 · 그림자 키를 덮음) → 3) 밀도 파일
///   → 4) 팔레트가 기본이 아니면 팔레트 키 17개 · 튜토리얼 펄스 색을 덮음 → 5) OvlTokenRef를 가리키는 값으로 바꿈(가리키는 키가 없으면 글꼴 층에서 찾음)
///   → 6) 붓이 없는 Ovl.Color.&lt;이름&gt;마다 얼린 SolidColorBrush Ovl.&lt;이름&gt;을 만든다.
/// 규칙: 1)~3)에서 같은 키를 두 층이 정의하면 예외다(키마다 소유 층은 하나). 덮기는 어두운 색 짝 파일과 팔레트만 허용한다.
/// 상태: 읽은 XAML 파일은 스레드마다 URI별로 캐시한다(시작 로딩 창 스레드와 UI 스레드가 따로 쓴다). 캐시한 값은 얼려서 같은 스레드의 여러 적용 사전이 함께 쓴다. 적용 사전은 만든 뒤 바꾸지 않는다.
/// 연관: OvlTokenDictionary(결과 사전), OvlTheme(교체), OvlTokenOwnership(소유 표 · 시험).
/// </summary>
internal static class OvlTokenComposer
{
    internal const string ColorPrefix = "Ovl.Color.";
    internal const string ShadowPrefix = "Ovl.Shadow.";
    private const string Base = "pack://application:,,,/OpenVisionLab.Wpf.Theme;component/Theme/OpenVisionLab/";
    // 읽은 XAML 사전 캐시는 스레드마다 따로 둔다. 시작 로딩 창이 별도 STA 스레드에서 같은 시각에 토큰을 합치기 때문이다(2026-12-05 경합 지적).
    // ResourceDictionary는 처음 읽을 때 값을 지연 생성하고, 그 값과 사전 내부 상태를 스레드 사이에서 나눠 쓰는 것을 WPF가 보장하지 않는다.
    // 스레드마다 한 번씩 읽는 비용(파일 4~5개)은 작고, 잠금 없이도 한 사전을 두 스레드가 동시에 만지지 않는다.
    [ThreadStatic]
    private static Dictionary<Uri, ResourceDictionary>? _cache;

    static OvlTokenComposer()
    {
        // pack:// 스킴은 WPF가 처음 쓸 때 등록한다. 앱보다 먼저 이 형식이 쓰일 수 있어(시험 호스트) 미리 등록한다.
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
    }

    internal static Uri ModeSource(OvlThemeMode mode) =>
        new(Base + (mode == OvlThemeMode.Dark ? "OpenVisionLab.Dark.xaml" : "OpenVisionLab.Light.xaml"));

    internal static Uri DensitySource { get; } = new(Base + "Density/OpenVisionLab.Density.Normal.xaml");

    internal static Uri TypographySource { get; } = new(Base + "OpenVisionLab.Typography.xaml");

    /// <summary>XAML 사전을 한 번 읽어 캐시한다. 얼릴 수 있는 값은 얼린다.</summary>
    internal static ResourceDictionary Load(Uri source)
    {
        var cache = _cache ??= new Dictionary<Uri, ResourceDictionary>();
        if (cache.TryGetValue(source, out var cached)) return cached;
        var dictionary = new ResourceDictionary { Source = source };
        foreach (var key in dictionary.Keys.Cast<object>().ToList())
        {
            if (dictionary[key] is Freezable { IsFrozen: false, CanFreeze: true } freezable) freezable.Freeze();
        }

        cache[source] = dictionary;
        return dictionary;
    }

    /// <summary>target을 비우고 mode · look · palette의 토큰 한 벌을 넣는다.</summary>
    internal static void Compose(ResourceDictionary target, OvlThemeMode mode, OvlLook look, OvlPalette palette)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(palette);
        if (mode == OvlThemeMode.System) throw new ArgumentException("Resolve System to Light or Dark before composing tokens.", nameof(mode));

        var values = Collect(mode, look);

        // 4) 팔레트: 기본 팔레트의 값은 모드 파일에 적혀 있다. 다른 팔레트면 그 키를 덮는다.
        if (!palette.IsDefault)
        {
            foreach (var (token, slot) in OvlPalette.TokenMap(mode))
            {
                var color = palette.GetColor(mode, slot);
                values[ColorPrefix + token] = color;
                values["Ovl." + token] = Frozen(color);
            }

            // 튜토리얼 펄스 링(OpenVisionLab.Motion.xaml, 기본 #800F766E)은 AccentStrong을 반투명(0x80)으로 따른다. 코드가 펄스를 만들 때 한 번 읽는다.
            var strong = palette.GetColor(mode, OvlPaletteColor.AccentStrong);
            values["Ovl.Motion.s6Pulse.Color"] = Color.FromArgb(0x80, strong.R, strong.G, strong.B);
        }

        // 5) 참조 풀기: 팔레트를 덮은 뒤에 풀어야 고름 막대 · 포커스 고리 색이 팔레트를 따라간다.
        Resolve(values);

        // 6) 붓 만들기
        foreach (var key in values.Keys.Where(k => k.StartsWith(ColorPrefix, StringComparison.Ordinal)).ToList())
        {
            var brushKey = "Ovl." + key[ColorPrefix.Length..];
            if (!values.ContainsKey(brushKey) && values[key] is Color color) values[brushKey] = Frozen(color);
        }

        target.Clear();
        foreach (var (key, value) in values) target[key] = value;
    }

    /// <summary>모드 · 룩 · 밀도 층을 합친 값(팔레트 · 참조 풀기 전). 두 층이 같은 키를 정의하면 InvalidOperationException.</summary>
    internal static Dictionary<string, object> Collect(OvlThemeMode mode, OvlLook look)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        void AddLayer(ResourceDictionary dictionary, string layer)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                var key = entry.Key as string ?? throw new InvalidOperationException($"{layer} has a non-string key '{entry.Key}'.");
                if (owners.TryGetValue(key, out var owner))
                    throw new InvalidOperationException($"Token '{key}' is defined by both {owner} and {layer}. Each token has one owning layer.");
                owners[key] = layer;
                values[key] = entry.Value!;
            }
        }

        AddLayer(Load(ModeSource(mode)), "mode " + mode);
        AddLayer(Load(look.Source), "look " + look.Id);
        if (mode == OvlThemeMode.Dark && (look.DarkSource ?? OvlLooks.Default.DarkSource) is { } darkSource)
        {
            foreach (DictionaryEntry entry in Load(darkSource))
            {
                var key = (string)entry.Key;
                if (!key.StartsWith(ColorPrefix, StringComparison.Ordinal) && !key.StartsWith(ShadowPrefix, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Dark look file {darkSource} may only override color and shadow tokens, not '{key}'.");
                if (!owners.TryGetValue(key, out var owner) || !owner.StartsWith("look ", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Dark look file {darkSource} defines '{key}', which the look '{look.Id}' does not own.");
                values[key] = entry.Value!;
            }
        }

        AddLayer(Load(DensitySource), "density Normal");
        return values;
    }

    private static void Resolve(Dictionary<string, object> values)
    {
        var typography = Load(TypographySource);
        foreach (var key in values.Keys.Where(k => values[k] is OvlTokenRef).ToList())
        {
            var reference = (OvlTokenRef)values[key];
            object? target = values.TryGetValue(reference.To, out var found) ? found : typography.Contains(reference.To) ? typography[reference.To] : null;
            if (target is null) throw new InvalidOperationException($"Token '{key}' refers to '{reference.To}', which no layer defines.");
            if (target is OvlTokenRef) throw new InvalidOperationException($"Token '{key}' refers to '{reference.To}', which is itself a reference. Only one step is allowed.");
            values[key] = target;
        }
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
