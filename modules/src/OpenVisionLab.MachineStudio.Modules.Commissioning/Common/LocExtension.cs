using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using OpenVisionLab.Localization;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning;

/// <summary>
/// 모듈 XAML에서 카탈로그 키(Key) 또는 한국어 문구(Text)를 현재 언어 글로 보인다. 언어를 바꾸면 열린 화면도 바뀐다.
/// 셸의 Loc · Tr 확장은 앱 어셈블리 안에 있어 모듈이 쓰지 않는다.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(LanguageRevision.Revision))
        {
            Source = LanguageRevision.Instance,
            Mode = BindingMode.OneWay,
            Converter = new LookupConverter(Key, Text),
        }.ProvideValue(serviceProvider);

    private sealed class LookupConverter(string key, string text) : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            key.Length > 0 ? OpenVisionLanguageService.T(key) : OpenVisionLanguageService.Tr(text);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}

/// <summary>언어가 바뀔 때마다 숫자를 올려 Loc 바인딩을 다시 읽게 한다. 앱이 끝날 때까지 하나만 둔다.</summary>
internal sealed class LanguageRevision : INotifyPropertyChanged
{
    public static LanguageRevision Instance { get; } = new();

    private LanguageRevision() => OpenVisionLanguageService.LanguageChanged += (_, _) =>
    {
        Revision++;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Revision)));
    };

    public int Revision { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>모듈 XAML에서 <c>{loc:Tr 한국어 문구}</c>를 현재 언어 글로 보인다(Loc의 Text와 같고 위치 인수를 받는다).</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new LocExtension { Text = Text }.ProvideValue(serviceProvider);
}
