using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.Localization;

namespace OpenVisionLab.MachineStudio.Modules.Learning;

/// <summary>바인딩된 한국어 문구를 현재 언어 글로 옮긴다. 문자열이 아니면 그대로 둔다.</summary>
public sealed class TrConverter : IValueConverter, IMultiValueConverter
{
    public static System.ComponentModel.INotifyPropertyChanged Language => LanguageRevision.Instance;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        "소" => OpenVisionLanguageService.T("Gallery.Filter.Small"),
        "중" => OpenVisionLanguageService.T("Gallery.Filter.Medium"),
        "대" => OpenVisionLanguageService.T("Gallery.Filter.Large"),
        "제어만" => OpenVisionLanguageService.T("Gallery.Filter.ControlsOnly"),
        "내장" => OpenVisionLanguageService.T("Gallery.Filter.BuiltIn"),
        "외부" => OpenVisionLanguageService.T("Gallery.Filter.External"),
        "내장 판정" => OpenVisionLanguageService.T("Gallery.Filter.BuiltInJudgement"),
        "외부 검사 프로그램" => OpenVisionLanguageService.T("Gallery.Filter.ExternalInspection"),
        string korean => OpenVisionLanguageService.Tr(korean),
        _ => value ?? string.Empty
    };

    // 필터 값은 한국어 원본을 유지하고 언어가 바뀌면 선택을 건드리지 않고 표시만 새로 읽는다.
    object IMultiValueConverter.Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        Convert(values[0], targetType, parameter, culture);

    object[] IMultiValueConverter.ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
