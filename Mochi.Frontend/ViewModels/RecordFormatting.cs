namespace Mochi.Frontend.ViewModels;

public static class RecordFormatting
{
    public static string Time(DateTimeOffset value)
    {
        var now = DateTimeOffset.Now;
        if (value.Date == now.Date)
        {
            return $"今天 {value:HH:mm}";
        }

        return value.Year == now.Year
            ? value.ToString("MM月dd日 HH:mm")
            : value.ToString("yyyy年M月d日 HH:mm");
    }

    public static string Weekday(DayOfWeek day) => "星期" + "日一二三四五六"[(int)day];
}
