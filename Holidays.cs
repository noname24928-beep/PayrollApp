using System.Globalization;

namespace PayrollApp;

/// يحسب العطلات الرسمية والأعياد لأي سنة (ثابتة بالميلادي + الأعياد الهجرية والقبطية)
public static class HolidayCalc
{
    public static List<Holiday> Compute(int year)
    {
        var list = new List<Holiday>();
        void Add(DateTime d, string n) => list.Add(new Holiday { Date = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Name = n });

        // أعياد ثابتة بالميلادي
        Add(new DateTime(year, 1, 7), "عيد الميلاد المجيد");
        Add(new DateTime(year, 1, 25), "عيد الشرطة");
        Add(new DateTime(year, 4, 25), "عيد تحرير سيناء");
        Add(new DateTime(year, 5, 1), "عيد العمال");
        Add(new DateTime(year, 6, 30), "ذكرى ثورة 30 يونيو");
        Add(new DateTime(year, 7, 23), "عيد الثورة");
        Add(new DateTime(year, 10, 6), "عيد القوات المسلحة");

        // شم النسيم = الاثنين بعد عيد القيامة القبطي (التقويم اليولياني + 13 يوم)
        Add(CopticEaster(year).AddDays(1), "شم النسيم");

        // الأعياد الهجرية (تقويم أم القرى - ممكن يختلف يوم عن الرؤية الرسمية، والنظام بيسمح بالتعديل)
        var hc = new UmAlQuraCalendar();
        for (var d = new DateTime(year, 1, 1); d.Year == year; d = d.AddDays(1))
        {
            int m = hc.GetMonth(d), day = hc.GetDayOfMonth(d);
            if (m == 1 && day == 1) Add(d, "رأس السنة الهجرية");
            if (m == 3 && day == 12) Add(d, "المولد النبوي الشريف");
            if (m == 10 && day == 1) { Add(d.AddDays(-1), "وقفة عيد الفطر المبارك"); Add(d, "عيد الفطر المبارك"); }
            if (m == 10 && (day == 2 || day == 3)) Add(d, "عيد الفطر المبارك");
            if (m == 12 && day == 9) Add(d, "وقفة عرفات");
            if (m == 12 && day >= 10 && day <= 13) Add(d, "عيد الأضحى المبارك");
        }
        return list;
    }

    static DateTime CopticEaster(int year)
    {
        int a = year % 4, b = year % 7, c = year % 19;
        int d = (19 * c + 15) % 30;
        int e = (2 * a + 4 * b - d + 34) % 7;
        int month = (d + e + 114) / 31;
        int day = ((d + e + 114) % 31) + 1;
        return new DateTime(year, month, day).AddDays(13);
    }
}

public static class HolidayUpdater
{
    static readonly string[] StdWords = { "عيد", "وقفة", "رأس السنة الهجرية", "المولد النبوي", "شم النسيم", "وقفة عرفات", "الشرطة", "تحرير سيناء",
        "العمال", "ثورة 30 يونيو", "ثورة 25 يناير", "الثورة", "القوات المسلحة", "الميلاد" };
    static bool IsStd(string name) => StdWords.Any(w => (name ?? "").Contains(w));

    /// يحدّث عطلات السنة: يمسح العطلات الرسمية القديمة للسنة ويكتب الجديدة، ويفضل العطلات اللي مش رسمية (اللي إنتي أضفتيها)
    public static int Apply(AppData d, int year)
    {
        var prefix = year.ToString() + "-";
        d.Holidays.RemoveAll(h => h.Date.StartsWith(prefix) && IsStd(h.Name));
        int n = 0;
        foreach (var h in HolidayCalc.Compute(year))
            if (!d.Holidays.Any(x => x.Date == h.Date)) { d.Holidays.Add(h); n++; }
        d.Holidays = d.Holidays.OrderBy(x => x.Date).ToList();
        return n;
    }

    /// أول مرة في السنة الجديدة (أو أول تشغيل): يحدّث السنة الحالية والجاية
    public static void Check(Store store)
    {
        var now = DateTime.Now;
        store.Write(d =>
        {
            if (d.Settings.HolidaysYear >= now.Year) return;
            int n = Apply(d, now.Year) + Apply(d, now.Year + 1);
            d.Settings.HolidaysYear = now.Year;
            store.Audit("النظام", "تحديث العطلات تلقائياً", $"{now.Year}: إضافة {n} عطلة");
        });
    }
}
