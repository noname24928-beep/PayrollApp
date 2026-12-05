using System.Globalization;

namespace PayrollApp;

public enum Kind { None, Attended, Leave, PermAbs, UnpermAbs }

public class SummaryRow
{
    public List<string> FileNames { get; set; } = new();
    public string EmpId { get; set; } = ""; public string Name { get; set; } = ""; public string Job { get; set; } = "";
    public int DaysAttended { get; set; } public int OfficialMin { get; set; } public int ActualMin { get; set; }
    public int OtMin { get; set; } public int DelayMin { get; set; } public int NetOtMin { get; set; }
    public int Weekly { get; set; } public int Annual { get; set; } public int Sick { get; set; } public int Casual { get; set; }
    public int Public { get; set; } public int Comp { get; set; } public int PermAbs { get; set; } public int UnpermAbs { get; set; }
}

public class DayRow
{
    public List<string> FileNames { get; set; } = new();
    public string AttKey { get; set; } = "";
    public List<AttFile> Files { get; set; } = new();
    public bool NextDay { get; set; }
    public string Date { get; set; } = ""; public string DayName { get; set; } = ""; public string Status { get; set; } = "";
    public string In { get; set; } = ""; public string Out { get; set; } = ""; public string Holiday { get; set; } = "";
    public string LeaveType { get; set; } = ""; public int BaseMin { get; set; } public int ActualMin { get; set; }
    public int OtRaw { get; set; } public int Ot { get; set; } public int Delay { get; set; }
    public decimal OtPay { get; set; } public decimal DelayDed { get; set; } public decimal AbsDed { get; set; }
    public bool PermAbs { get; set; } public bool UnpermAbs { get; set; } public string Notes { get; set; } = "";
}

public class HolidayWork { public string Date { get; set; } = ""; public string Name { get; set; } = ""; public string Choice { get; set; } = ""; }

public class PayrollRow
{
    public string EmpId { get; set; } = ""; public string Name { get; set; } = ""; public string Job { get; set; } = "";
    public string From { get; set; } = ""; public string To { get; set; } = "";
    public decimal Basic { get; set; } public decimal Allowances { get; set; } public decimal Daily { get; set; } public decimal Hourly { get; set; }
    public int DaysAttended { get; set; } public int OtMin { get; set; } public int DelayMin { get; set; }
    public int Weekly { get; set; } public int Annual { get; set; } public int Sick { get; set; } public int Casual { get; set; }
    public int Public { get; set; } public int Comp { get; set; }
    public int PermAbs { get; set; } public int UnpermAbs { get; set; }
    public List<HolidayWork> HolidayWorked { get; set; } = new();
    public int WeeklyEntitlement { get; set; } public int WeeklyUsed { get; set; } public int UnusedDays { get; set; }
    public string UnusedChoice { get; set; } = "";
    public decimal OtPay { get; set; } public decimal DelayDed { get; set; } public decimal AbsDed { get; set; }
    public decimal HolidayPay { get; set; } public int HolidayLeaveDays { get; set; }
    public decimal UnusedCash { get; set; } public int UnusedCarry { get; set; }
    public decimal ExtraAdd { get; set; } public decimal ExtraDeduct { get; set; } public string Note { get; set; } = "";
    public decimal Net { get; set; }
    public bool SalaryMissing { get; set; }
    public List<DayRow> Rows { get; set; } = new();
}


public class ShiftGridCell { public string Date { get; set; } = ""; public string Name { get; set; } = ""; public bool Off { get; set; } public string In { get; set; } = ""; public string Out { get; set; } = ""; public bool Over { get; set; } }
public class ShiftGridRow { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public string Job { get; set; } = ""; public List<ShiftGridCell> Cells { get; set; } = new(); }

public static class Engine
{
    static readonly string[] DayNames = { "الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
    public static string DayName(DateOnly d) => DayNames[(int)d.DayOfWeek];
    public static DateOnly? D(string s) => DateOnly.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    public static string S(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static int? ParseMin(string t)
    {
        if (string.IsNullOrWhiteSpace(t)) return null;
        t = t.Trim().Replace("صباحاً", "AM").Replace("صباحا", "AM").Replace("مساءً", "PM").Replace("مساء", "PM");
        bool pm = t.EndsWith("PM", true, CultureInfo.InvariantCulture), am = t.EndsWith("AM", true, CultureInfo.InvariantCulture);
        t = t.Replace("AM", "").Replace("PM", "").Replace("am", "").Replace("pm", "").Trim();
        var p = t.Split(':');
        if (!int.TryParse(p[0], out var h)) return null;
        int m = 0;
        if (p.Length > 1 && !int.TryParse(p[1], out m)) return null;
        if (h < 0 || h > 23 || m < 0 || m > 59) return null;
        if (pm && h < 12) h += 12;
        if (am && h == 12) h = 0;
        return h * 60 + m;
    }

    public static string Hm(int? m) => m == null ? "" : $"{m / 60:00}:{m % 60:00}";

    /// يحسب ساعات العمل الفعلية والإضافي الخام والتأخير (بالدقائق)
    public static void Recalc(Att a)
    {
        a.ActualMin = a.OtMin = a.DelayMin = 0;
        var i = ParseMin(a.In); var o = ParseMin(a.Out);
        if (i == null || o == null) return;
        int diff = o.Value - i.Value;
        if (a.NextDay || diff < 0) diff += 1440;
        a.ActualMin = diff;
        int baseMin = (int)Math.Round(a.BaseHours * 60);
        if (diff > baseMin) a.OtMin = diff - baseMin;
        else if (diff > 0 && diff < baseMin) a.DelayMin = baseMin - diff;
    }

    public static int RoundMin(int m, string mode) => mode switch
    {
        "nearest15" => ((m + 7) / 15) * 15,
        "up15" => ((m + 14) / 15) * 15,
        "down15" => (m / 15) * 15,
        _ => m
    };

    public static Kind Classify(Att a, out string leaveCat)
    {
        leaveCat = "";
        if (a.AbsUnperm) return Kind.UnpermAbs;
        if (a.AbsPerm) return Kind.PermAbs;
        if (a.ActualMin > 0 || !string.IsNullOrEmpty(a.In) || !string.IsNullOrEmpty(a.Out)) return Kind.Attended;
        var lt = LeaveTypes.Normalize(a.LeaveType);
        if (lt != "") { leaveCat = lt; return Kind.Leave; }
        return Kind.None;
    }

    public static bool HolidayName(AppData d, string date, out string name)
    {
        var h = d.Holidays.FirstOrDefault(x => x.Date == date);
        name = h?.Name ?? "";
        return h != null;
    }

    static bool MatchEmp(string q, string id, string name) =>
        string.IsNullOrWhiteSpace(q) || id == q.Trim() || (name ?? "").Contains(q.Trim(), StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<Att> Filter(AppData d, string q, string from, string to) =>
        d.Attendance.Where(a => MatchEmp(q, a.EmpId, a.EmpName)
            && (string.IsNullOrEmpty(from) || string.CompareOrdinal(a.Date, from) >= 0)
            && (string.IsNullOrEmpty(to) || string.CompareOrdinal(a.Date, to) <= 0));

    public static (string from, string to) Cycle(Settings s, DateOnly day)
    {
        int sd = Math.Clamp(s.PayrollStartDay, 1, 28);
        var start = day.Day >= sd ? new DateOnly(day.Year, day.Month, sd) : new DateOnly(day.Year, day.Month, sd).AddMonths(-1);
        var end = sd == 1 ? start.AddMonths(1).AddDays(-1) : start.AddMonths(1).AddDays(-1);
        return (S(start), S(end));
    }

    // ------------------------------------------------------------ الملخص الشهري
    public static List<SummaryRow> Summary(AppData d, string q, string from, string to)
    {
        var res = new Dictionary<string, SummaryRow>();
        foreach (var a in Filter(d, q, from, to).OrderBy(x => x.Date))
        {
            if (!res.TryGetValue(a.EmpId, out var r))
                res[a.EmpId] = r = new SummaryRow { EmpId = a.EmpId, Name = a.EmpName, Job = a.Job };
            var k = Classify(a, out var cat);
            r.FileNames.AddRange(a.Files.Select(f => f.Name));
            switch (k)
            {
                case Kind.Attended:
                    r.DaysAttended++;
                    r.OfficialMin += (int)Math.Round(a.BaseHours * 60);
                    r.ActualMin += a.ActualMin;
                    break;
                case Kind.Leave:
                    if (cat == LeaveTypes.Weekly) r.Weekly++;
                    else if (cat == LeaveTypes.Sick) r.Sick++;
                    else if (cat == LeaveTypes.Casual) r.Casual++;
                    else if (cat == LeaveTypes.Public) r.Public++;
                    else if (cat == LeaveTypes.Comp) r.Comp++;
                    else r.Annual++;
                    break;
                case Kind.PermAbs: r.PermAbs++; break;
                case Kind.UnpermAbs: r.UnpermAbs++; break;
            }
            if (k == Kind.Attended)
            {
                r.OtMin += RoundMin(a.OtMin, d.Settings.OtRounding);
                r.DelayMin += RoundMin(a.DelayMin, d.Settings.DelayRounding);
            }
        }
        foreach (var r in res.Values) r.NetOtMin = Math.Max(0, r.OtMin - r.DelayMin);
        return res.Values.OrderBy(x => int.TryParse(x.EmpId, out var n) ? n : 9999).ThenBy(x => x.EmpId).ToList();
    }

    // ------------------------------------------------------------ المرتبات
    public static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    public static PayrollRow Payroll(AppData d, Employee e, string from, string to)
    {
        var s = d.Settings;
        var dec = d.Decisions.FirstOrDefault(x => x.EmpId == e.Id && x.From == from && x.To == to);
        var p = new PayrollRow { EmpId = e.Id, Name = e.Name, Job = e.Job, From = from, To = to };
        p.Basic = dec != null && dec.BasicOverride >= 0 ? dec.BasicOverride : e.BasicSalary;
        p.Allowances = dec != null && dec.AllowOverride >= 0 ? dec.AllowOverride : e.Allowances;
        p.SalaryMissing = p.Basic <= 0;
        p.Daily = p.Basic / s.DaysInMonth;
        p.Hourly = p.Daily / (decimal)s.PayHoursPerDay;
        decimal perMin = p.Hourly / 60m * (decimal)s.OtMultiplier;
        decimal perMinDelay = p.Hourly / 60m;

        foreach (var a in d.Attendance.Where(x => x.EmpId == e.Id
                     && string.CompareOrdinal(x.Date, from) >= 0 && string.CompareOrdinal(x.Date, to) <= 0).OrderBy(x => x.Date))
        {
            var k = Classify(a, out var cat);
            var dd = D(a.Date) ?? new DateOnly(2000, 1, 1);
            var row = new DayRow
            {
                Date = a.Date, DayName = DayName(dd), In = a.In, Out = a.Out, Holiday = a.Holiday, LeaveType = a.LeaveType, FileNames = a.Files.Select(f => f.Name).ToList(), NextDay = a.NextDay, AttKey = a.Key, Files = a.Files.ToList(),
                BaseMin = 0, ActualMin = a.ActualMin, Notes = a.Notes,
                PermAbs = k == Kind.PermAbs, UnpermAbs = k == Kind.UnpermAbs
            };
            switch (k)
            {
                case Kind.Attended:
                    p.DaysAttended++;
                    row.BaseMin = (int)Math.Round(a.BaseHours * 60);
                    row.Status = "حضور";
                    row.OtRaw = a.OtMin;
                    row.Ot = RoundMin(a.OtMin, s.OtRounding);
                    row.Delay = RoundMin(a.DelayMin, s.DelayRounding);
                    row.OtPay = R2(row.Ot * perMin);
                    row.DelayDed = R2(row.Delay * perMinDelay);
                    p.OtMin += row.Ot; p.DelayMin += row.Delay;
                    bool hw = HolidayName(d, a.Date, out var hn) || (a.Holiday != "" && !a.Holiday.Contains("رمضان"));
                    if (hw)
                    {
                        if (hn == "") hn = a.Holiday;
                        row.Status = "حضور في عطلة رسمية";
                        string ch = dec != null && dec.HolidayChoices.TryGetValue(a.Date, out var c0) ? c0 : s.DefaultHolidayChoice;
                        p.HolidayWorked.Add(new HolidayWork { Date = a.Date, Name = hn, Choice = ch });
                    }
                    break;
                case Kind.Leave:
                    row.Status = cat;
                    if (cat == LeaveTypes.Weekly) p.Weekly++;
                    else if (cat == LeaveTypes.Sick) p.Sick++;
                    else if (cat == LeaveTypes.Casual) p.Casual++;
                    else if (cat == LeaveTypes.Public) p.Public++;
                    else if (cat == LeaveTypes.Comp) p.Comp++;
                    else p.Annual++;
                    break;
                case Kind.PermAbs:
                    p.PermAbs++; row.Status = "غياب بإذن";
                    row.AbsDed = R2(p.Daily * (decimal)s.AbsPermDays); break;
                case Kind.UnpermAbs:
                    p.UnpermAbs++; row.Status = "غياب بدون إذن";
                    row.AbsDed = R2(p.Daily * (decimal)s.AbsUnpermDays); break;
                default: row.Status = "—"; break;
            }
            p.Rows.Add(row);
        }

        p.OtPay = R2(p.Rows.Sum(x => x.OtPay));
        p.DelayDed = R2(p.Rows.Sum(x => x.DelayDed));
        p.AbsDed = R2(p.Rows.Sum(x => x.AbsDed));

        foreach (var h in p.HolidayWorked)
        {
            if (h.Choice == "paid1") p.HolidayPay += p.Daily;
            else if (h.Choice == "paid2") p.HolidayPay += p.Daily * 2;
            else if (h.Choice == "leave") p.HolidayLeaveDays++;
        }
        p.HolidayPay = R2(p.HolidayPay);

        var f = D(from); var t = D(to);
        int days = f != null && t != null ? Math.Max(1, t.Value.DayNumber - f.Value.DayNumber + 1) : s.DaysInMonth;
        p.WeeklyEntitlement = (int)Math.Round(s.WeeklyOffPerPeriod * (double)days / s.DaysInMonth, MidpointRounding.AwayFromZero);
        p.WeeklyUsed = p.Weekly;
        p.UnusedDays = p.DaysAttended > 0 ? Math.Max(0, p.WeeklyEntitlement - p.WeeklyUsed) : 0;
        p.UnusedChoice = dec != null && dec.UnusedChoice != "" ? dec.UnusedChoice : s.DefaultUnusedChoice;
        if (p.UnusedChoice == "cash") p.UnusedCash = R2(p.UnusedDays * p.Daily);
        else if (p.UnusedChoice == "carry") p.UnusedCarry = p.UnusedDays;

        p.ExtraAdd = dec?.ExtraAdd ?? 0; p.ExtraDeduct = dec?.ExtraDeduct ?? 0; p.Note = dec?.Note ?? "";
        p.Net = R2(p.Basic + p.Allowances + p.OtPay + p.HolidayPay + p.UnusedCash + p.ExtraAdd
                   - p.DelayDed - p.AbsDed - p.ExtraDeduct);
        return p;
    }

    // ------------------------------------------------------------ التبس
    public static List<TipRow> TipsDays(AppData d, string from, string to)
    {
        var days = new Dictionary<string, HashSet<string>>();
        var names = new Dictionary<string, string>();
        foreach (var a in Filter(d, "", from, to))
        {
            if (Classify(a, out _) != Kind.Attended) continue;
            if (!days.TryGetValue(a.EmpId, out var set)) days[a.EmpId] = set = new HashSet<string>();
            set.Add(a.Date);
            names[a.EmpId] = d.Employees.FirstOrDefault(x => x.Id == a.EmpId)?.Name ?? a.EmpName;
        }
        return days.Select(k => new TipRow { EmpId = k.Key, Name = names[k.Key], Days = k.Value.Count })
                   .OrderBy(x => int.TryParse(x.EmpId, out var n) ? n : 9999).ToList();
    }

    /// توزيع المبلغ بنسبة أيام الحضور مع تقريب لأقرب وحدة وتوزيع الباقي بطريقة الأكبر كسراً
    public static void TipsAmounts(List<TipRow> rows, decimal total, decimal unit)
    {
        if (unit <= 0) unit = 0.01m;
        decimal sumDays = rows.Where(r => !r.Excluded).Sum(r => (decimal)r.Days);
        foreach (var r in rows) { r.Share = 0; r.Amount = 0; }
        if (sumDays <= 0 || total <= 0) return;
        long units = (long)Math.Round(total / unit);
        var act = rows.Where(r => !r.Excluded && r.Days > 0).ToList();
        var calc = act.Select(r => new { r, exact = r.Days / sumDays * units }).ToList();
        foreach (var c in calc) { c.r.Share = c.r.Days / sumDays; c.r.Amount = Math.Floor(c.exact) * unit; }
        long used = calc.Sum(c => (long)Math.Floor(c.exact));
        long left = units - used;
        foreach (var c in calc.OrderByDescending(c => c.exact - Math.Floor(c.exact)).ThenByDescending(c => c.r.Days))
        {
            if (left <= 0) break;
            c.r.Amount += unit; left--;
        }
    }

    // ------------------------------------------------------------ جدول الشيفتات
    public static int JobRank(string j)
    {
        j ??= "";
        if (j.Contains("مدير")) return 1;
        if (j.Contains("مسئول")) return 2;
        if (j.Contains("شيفات") && !j.Contains("مساعد")) return 3;
        if (j.Contains("مساعد")) return 4;
        if (j.Contains("كاشير")) return 5;
        if (j.Contains("تصنيع")) return 6;
        if (j.Contains("سائق")) return 7;
        if (j.Contains("استيور")) return 8;
        return 9;
    }

    public static string Norm(string t)
    {
        t = (t ?? "").Trim().Replace("أ", "ا").Replace("إ", "ا").Replace("آ", "ا");
        return t.StartsWith("ال") ? t.Substring(2) : t;
    }

    public static string Grade(double pct) => pct >= 0.9 ? "ممتاز" : pct >= 0.8 ? "جيد جداً" : pct >= 0.65 ? "جيد" : "بحاجة لتطوير";

    /// جدول الشيفتات: الافتراضي من بيانات الموظف، ولكل يوم تعديل لو موجود
    public static List<ShiftGridRow> BuildSchedule(AppData d, DateOnly start)
    {
        var st = d.Settings;
        var days = Enumerable.Range(0, 7).Select(i => start.AddDays(i)).ToList();
        var emps = d.Employees.Where(e => e.Active && e.InSchedule)
            .OrderBy(e => JobRank(e.Job)).ThenBy(e => int.TryParse(e.Id, out var n) ? n : 9999).ThenBy(e => e.Id).ToList();
        return emps.Select(e => new ShiftGridRow
        {
            Id = e.Id, Name = e.Name, Job = e.Job,
            Cells = days.Select(dy =>
            {
                var date = S(dy);
                var inT = !string.IsNullOrEmpty(e.ShiftIn) ? e.ShiftIn : st.DefaultShiftIn;
                var outT = !string.IsNullOrEmpty(e.ShiftOut) ? e.ShiftOut : (e.Female ? st.WomenShiftOut : st.DefaultShiftOut);
                var off = !string.IsNullOrEmpty(e.WeeklyOff) && Norm(DayName(dy)) == Norm(e.WeeklyOff);
                var c = new ShiftGridCell { Date = date, Name = DayName(dy), Off = off, In = inT, Out = outT };
                var ov = d.Shifts.FirstOrDefault(x => x.EmpId == e.Id && x.Date == date);
                if (ov != null)
                {
                    c.Over = true;
                    c.Off = ov.Off;
                    if (!ov.Off) { c.In = ov.In != "" ? ov.In : inT; c.Out = ov.Out != "" ? ov.Out : outT; }
                }
                return c;
            }).ToList()
        }).ToList();
    }
}
