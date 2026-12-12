using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVisionLab.Machine.Core.Kinds;

/// <summary>
/// 역할: 이름으로 저장하는 종류 enum(단계 · 장치 · 배치 부품)에 이 판이 정의하지 않은 이름을 받아들이게 한다.
/// 정의된 이름은 enum 값 그대로 쓴다. 모르는 이름은 프로세스 안에서 처음 본 순서로 확장 값(정수 <see cref="FirstExtensionValue"/> 이상)을 받고,
/// 저장할 때는 원래 이름으로 다시 쓴다. 그래서 확장 모듈이 없는 판에서 열고 저장해도 종류 이름이 바뀌지 않는다.
/// 확장 모듈은 <see cref="Of"/>로 자기 종류 값을 얻어 비교한다(상수 패턴 대신 == 비교).
/// 주의: 확장 값의 정수는 프로세스마다 달라질 수 있으므로 정수로 저장 · 비교 · 정렬하지 않는다. 이름은 <see cref="NameOf"/>로 얻는다.
/// </summary>
public static class OpenEnum<TEnum> where TEnum : struct, Enum
{
    public const int FirstExtensionValue = 100_000;

    private static readonly ConcurrentDictionary<string, TEnum> ByName = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<int, string> NameByValue = new();
    private static readonly object Gate = new();
    private static int _next = FirstExtensionValue;

    static OpenEnum()
    {
        if (Enum.GetUnderlyingType(typeof(TEnum)) != typeof(int))
            throw new InvalidOperationException($"{typeof(TEnum).Name} must be backed by int.");
    }

    /// <summary>이름에 맞는 값. 정의된 이름(대소문자 무시)은 그 enum 값, 처음 보는 이름은 새 확장 값을 돌려준다.</summary>
    public static TEnum Of(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Enum.TryParse<TEnum>(name, ignoreCase: true, out var defined) && Enum.IsDefined(defined) && !char.IsDigit(name[0]) && name[0] != '-')
            return defined;
        if (ByName.TryGetValue(name, out var known)) return known;
        lock (Gate)
        {
            if (ByName.TryGetValue(name, out known)) return known;
            var raw = _next++;
            var value = (TEnum)Enum.ToObject(typeof(TEnum), raw);
            NameByValue[raw] = name;
            ByName[name] = value;
            return value;
        }
    }

    /// <summary>저장 · 표시용 이름. 정의된 값은 enum 이름, 확장 값은 처음 받은 이름이다.</summary>
    public static string NameOf(TEnum value)
    {
        var raw = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        return NameByValue.TryGetValue(raw, out var name) ? name : value.ToString();
    }

    /// <summary>이 판의 enum에 정의되지 않은 확장 값이면 true.</summary>
    public static bool IsExtension(TEnum value) => !Enum.IsDefined(value);
}

/// <summary>
/// <see cref="OpenEnum{TEnum}"/>를 쓰는 JSON 변환기. 형식에 붙인다: [JsonConverter(typeof(OpenEnumJsonConverter&lt;T&gt;))].
/// 읽기: 문자열은 이름, 숫자는 그 정수(옛 파일 호환, JsonStringEnumConverter와 같음). 쓰기: 항상 이름 문자열.
/// </summary>
public sealed class OpenEnumJsonConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String when reader.GetString() is { Length: > 0 } name => OpenEnum<TEnum>.Of(name),
        JsonTokenType.Number when reader.TryGetInt32(out var raw) => (TEnum)Enum.ToObject(typeof(TEnum), raw),
        _ => throw new JsonException($"The JSON value could not be converted to {typeof(TEnum).Name}.")
    };

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WriteStringValue(OpenEnum<TEnum>.NameOf(value));

    public override TEnum ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        OpenEnum<TEnum>.Of(reader.GetString() ?? throw new JsonException($"Empty {typeof(TEnum).Name} key."));

    public override void WriteAsPropertyName(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
        writer.WritePropertyName(OpenEnum<TEnum>.NameOf(value));
}
