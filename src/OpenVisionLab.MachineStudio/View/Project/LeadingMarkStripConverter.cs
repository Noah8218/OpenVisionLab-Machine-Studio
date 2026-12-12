using System.Globalization;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>
/// 시안 v24 E09: 목록 머리 문제 단추는 선 아이콘 + 숫자만 보인다. 뷰모델 글("⚠ 2")은 다른 화면 · 시험이 그대로 쓰므로
/// 화면에서만 앞의 기호와 공백을 떼어 숫자만 남긴다.
/// </summary>
public sealed class LeadingMarkStripConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text ? text.TrimStart('⚠', ' ', ' ') : value ?? string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
