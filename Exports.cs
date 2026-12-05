namespace PayrollApp;

public static class Exports
{
    static double Dur(int min) => min / 1440.0;

    public static string AttachRoot = "";
    const int EMU = 9525;

    static string AttText(DayRow x) => x.Files.Count == 0 ? "" : $"📎 {x.Files.Count} مرفق\n" + string.Join("، ", x.FileNames);

    static string FileLink(string key, AttFile f)
    {
        var p = Path.Combine(AttachRoot, key, f.Id + Path.GetExtension(f.Name).ToLowerInvariant());
        return new Uri(p).AbsoluteUri;
    }

    /// صورة مصغّرة للصور، وأيقونة البرنامج للملفات التانية (ورد، إكسيل، PDF، ...)
    static (byte[]? data, string ext, bool icon) Thumb(string key, AttFile f)
    {
        var e0 = Path.GetExtension(f.Name).ToLowerInvariant();
        try
        {
            var tp = Path.Combine(AttachRoot, key, f.Id + ".thumb.jpg");
            if (f.HasThumb && File.Exists(tp)) return (File.ReadAllBytes(tp), "jpeg", false);
            if (e0 is ".png" or ".gif" or ".jpg" or ".jpeg")
            {
                var op = Path.Combine(AttachRoot, key, f.Id + e0);
                if (File.Exists(op) && new FileInfo(op).Length < 3L * 1024 * 1024)
                    return (File.ReadAllBytes(op), e0 == ".png" ? "png" : e0 == ".gif" ? "gif" : "jpeg", false);
            }
        }
        catch { }
        var icon = e0 switch { ".doc" or ".docx" => "word", ".xls" or ".xlsx" => "excel", ".pdf" => "pdf", _ => "file" };
        var ip = Path.Combine(AppContext.BaseDirectory, "icons", icon + ".png");
        return File.Exists(ip) ? (File.ReadAllBytes(ip), "png", true) : (null, "png", true);
    }

    static void AddFileImages(XlsxBook.Sheet sh, int r, int col, string key, List<AttFile> files)
    {
        if (files == null || files.Count == 0) return;
        sh.Heights[r] = Math.Max(sh.Heights.TryGetValue(r, out var h0) ? h0 : 18, 66);
        int slot = 0;
        foreach (var f in files)
        {
            if (slot >= 3) break;
            var (data, ext, icon) = Thumb(key, f);
            if (data != null)
            {
                int w = icon ? 30 : 72, hh = icon ? 30 : 54;
                sh.Images.Add(new XImg
                {
                    Row = r - 1, Col = col - 1, ColOff = (long)(slot * 84 + 8) * EMU, RowOff = 8L * EMU,
                    Cx = (long)w * EMU, Cy = (long)hh * EMU, Data = data, Ext = ext, Link = FileLink(key, f)
                });
            }
            slot++;
        }
    }

    static XlsxBook.Sheet TitleBlock(XlsxBook b, string sheetName, AppData d, string title, string sub, int cols)
    {
        var sh = b.Add(sheetName);
        sh.Set(1, 1, $"{d.Settings.CompanyName} - {title}", XlsxBook.Title);
        sh.Merge(1, 1, 1, cols); sh.FillStyle(1, 1, cols, XlsxBook.Title); sh.Heights[1] = 28;
        sh.Set(2, 1, sub, XlsxBook.Sub);
        sh.Merge(2, 1, 2, cols); sh.FillStyle(2, 1, cols, XlsxBook.Sub);
        return sh;
    }

    static string Period(string from, string to) => $"الفترة: من {(string.IsNullOrEmpty(from) ? "البداية" : from)} إلى {(string.IsNullOrEmpty(to) ? "النهاية" : to)}";

    public static XlsxBook Summary(AppData d, string emp, string from, string to)
    {
        var b = new XlsxBook();
        string[] h = { "الكود", "الاسم", "الوظيفة", "أيام الحضور", "ساعات رسمية", "ساعات فعلية", "إضافي", "تأخير", "صافي الإضافي", "إجازة أسبوعية", "من الرصيد", "مرضي", "عارضة", "عطلة رسمية", "إجازة بديلة", "غياب بإذن", "غياب بدون إذن", "المرفقات" };
        var sh = TitleBlock(b, "التقرير الشهري", d, "التقرير الشهري المختصر", Period(from, to), h.Length);
        for (int i = 0; i < h.Length; i++) { sh.Set(4, i + 1, h[i], XlsxBook.Header); sh.Widths[i + 1] = i == 1 ? 24 : i == 2 ? 16 : 12; }
        sh.Heights[4] = 30; sh.FreezeRow = 4;
        int r = 5;
        var rows = Engine.Summary(d, emp, from, to);
        foreach (var x in rows)
        {
            object[] v = { x.EmpId, x.Name, x.Job, x.DaysAttended, Dur(x.OfficialMin), Dur(x.ActualMin), Dur(x.OtMin), Dur(x.DelayMin), Dur(x.NetOtMin), x.Weekly, x.Annual, x.Sick, x.Casual, x.Public, x.Comp, x.PermAbs, x.UnpermAbs, string.Join("، ", x.FileNames) };
            for (int c = 0; c < v.Length; c++)
                sh.Set(r, c + 1, v[c], c >= 4 && c <= 8 ? XlsxBook.CellDur : (c >= 3 && c < 17) ? XlsxBook.CellInt : XlsxBook.Cell);
            r++;
        }
        sh.Set(r, 1, "الإجمالي", XlsxBook.Total); sh.Merge(r, 1, r, 3); sh.FillStyle(r, 1, 3, XlsxBook.Total);
        sh.Set(r, 4, rows.Sum(x => x.DaysAttended), XlsxBook.Total);
        sh.Set(r, 5, Dur(rows.Sum(x => x.OfficialMin)), XlsxBook.TotalDur);
        sh.Set(r, 6, Dur(rows.Sum(x => x.ActualMin)), XlsxBook.TotalDur);
        sh.Set(r, 7, Dur(rows.Sum(x => x.OtMin)), XlsxBook.TotalDur);
        sh.Set(r, 8, Dur(rows.Sum(x => x.DelayMin)), XlsxBook.TotalDur);
        sh.Set(r, 9, Dur(Math.Max(0, rows.Sum(x => x.OtMin) - rows.Sum(x => x.DelayMin))), XlsxBook.TotalDur);
        int[] sums = { rows.Sum(x => x.Weekly), rows.Sum(x => x.Annual), rows.Sum(x => x.Sick), rows.Sum(x => x.Casual), rows.Sum(x => x.Public), rows.Sum(x => x.Comp), rows.Sum(x => x.PermAbs), rows.Sum(x => x.UnpermAbs) };
        for (int i = 0; i < sums.Length; i++) sh.Set(r, 10 + i, sums[i], XlsxBook.Total);
        return b;
    }

    static void DayRows(XlsxBook.Sheet sh, ref int r, PayrollRow p, bool money)
    {
        string[] h = money
            ? new[] { "التاريخ", "اليوم", "الحالة", "عطلة", "حضور", "انصراف", "ساعات فعلية", "إضافي", "تأخير", "قيمة الإضافي", "خصم التأخير", "خصم الغياب", "ملاحظات", "المرفقات" }
            : new[] { "التاريخ", "اليوم", "الحالة", "عطلة", "حضور", "انصراف", "ساعات رسمية", "ساعات فعلية", "إضافي", "تأخير", "ملاحظات", "المرفقات" };
        for (int i = 0; i < h.Length; i++) { sh.Set(r, i + 1, h[i], XlsxBook.Header); sh.Widths[i + 1] = i == h.Length - 1 ? 42 : 13; }
        r++;
        foreach (var x in p.Rows)
        {
            sh.Set(r, 1, x.Date); sh.Set(r, 2, x.DayName); sh.Set(r, 3, x.Status); sh.Set(r, 4, x.Holiday); sh.Set(r, 5, x.In); sh.Set(r, 6, x.Out + (x.NextDay && x.Out != "" ? " (ثاني يوم)" : ""));
            if (money)
            {
                sh.Set(r, 7, Dur(x.ActualMin), XlsxBook.CellDur); sh.Set(r, 8, Dur(x.Ot), XlsxBook.CellDur); sh.Set(r, 9, Dur(x.Delay), XlsxBook.CellDur);
                sh.Set(r, 10, x.OtPay, XlsxBook.Money); sh.Set(r, 11, x.DelayDed, XlsxBook.Money); sh.Set(r, 12, x.AbsDed, XlsxBook.Money); sh.Set(r, 13, x.Notes); sh.Set(r, 14, AttText(x), XlsxBook.Top); AddFileImages(sh, r, 14, x.AttKey, x.Files);
            }
            else
            {
                sh.Set(r, 7, Dur(x.BaseMin), XlsxBook.CellDur); sh.Set(r, 8, Dur(x.ActualMin), XlsxBook.CellDur);
                sh.Set(r, 9, Dur(x.Ot), XlsxBook.CellDur); sh.Set(r, 10, Dur(x.Delay), XlsxBook.CellDur); sh.Set(r, 11, x.Notes); sh.Set(r, 12, AttText(x), XlsxBook.Top); AddFileImages(sh, r, 12, x.AttKey, x.Files);
            }
            r++;
        }
    }

    public static XlsxBook Detail(AppData d, string emp, string from, string to)
    {
        var b = new XlsxBook();
        var ids = Engine.Filter(d, emp, from, to).Select(a => a.EmpId).Distinct().OrderBy(i => int.TryParse(i, out var n) ? n : 9999).ToList();
        if (ids.Count == 0) { var s0 = TitleBlock(b, "التقرير التفصيلي", d, "التقرير التفصيلي", Period(from, to), 11); s0.Set(4, 1, "لا توجد بيانات في هذه الفترة", XlsxBook.Bold); return b; }
        foreach (var id in ids)
        {
            var e = d.Employees.FirstOrDefault(x => x.Id == id) ?? new Employee { Id = id, Name = id };
            var p = Engine.Payroll(d, e, string.IsNullOrEmpty(from) ? "0000-01-01" : from, string.IsNullOrEmpty(to) ? "9999-12-31" : to);
            var sh = TitleBlock(b, $"{e.Id}-{e.Name}", d, "التقرير التفصيلي للحضور", $"{e.Name} | {e.Job} | {Period(from, to)}", 12);
            int r = 4;
            DayRows(sh, ref r, p, false);
            sh.Set(r, 1, "الإجمالي", XlsxBook.Total); sh.Merge(r, 1, r, 6); sh.FillStyle(r, 1, 6, XlsxBook.Total);
            sh.Set(r, 7, Dur(p.Rows.Sum(x => x.BaseMin)), XlsxBook.TotalDur); sh.Set(r, 8, Dur(p.Rows.Sum(x => x.ActualMin)), XlsxBook.TotalDur);
            sh.Set(r, 9, Dur(p.OtMin), XlsxBook.TotalDur); sh.Set(r, 10, Dur(p.DelayMin), XlsxBook.TotalDur); sh.Set(r, 11, $"أيام الحضور: {p.DaysAttended}", XlsxBook.Total);
        }
        return b;
    }

    public static XlsxBook PayrollBook(AppData d, string emp, string from, string to)
    {
        var b = new XlsxBook();
        var ids = Engine.Filter(d, emp, from, to).Select(a => a.EmpId).Distinct().OrderBy(i => int.TryParse(i, out var n) ? n : 9999).ToList();
        var all = ids.Select(id => Engine.Payroll(d, d.Employees.FirstOrDefault(x => x.Id == id) ?? new Employee { Id = id, Name = id }, from, to)).ToList();

        var ov = TitleBlock(b, "كشف المرتبات", d, "كشف المرتبات", Period(from, to), 14);
        string[] h = { "الكود", "الاسم", "الأساسي", "البدلات", "أيام الحضور", "قيمة الإضافي", "تعويض العطلات", "بدل الإجازات", "إضافات", "خصم التأخير", "خصم الغياب", "خصومات أخرى", "الصافي", "ملاحظة" };
        for (int i = 0; i < h.Length; i++) { ov.Set(4, i + 1, h[i], XlsxBook.Header); ov.Widths[i + 1] = i == 1 ? 24 : i == 13 ? 24 : 13; }
        ov.Heights[4] = 30; ov.FreezeRow = 4;
        int r = 5;
        foreach (var p in all)
        {
            ov.Set(r, 1, p.EmpId); ov.Set(r, 2, p.Name); ov.Set(r, 3, p.Basic, XlsxBook.Money); ov.Set(r, 4, p.Allowances, XlsxBook.Money); ov.Set(r, 5, p.DaysAttended, XlsxBook.CellInt);
            ov.Set(r, 6, p.OtPay, XlsxBook.Money); ov.Set(r, 7, p.HolidayPay, XlsxBook.Money); ov.Set(r, 8, p.UnusedCash, XlsxBook.Money); ov.Set(r, 9, p.ExtraAdd, XlsxBook.Money);
            ov.Set(r, 10, p.DelayDed, XlsxBook.Money); ov.Set(r, 11, p.AbsDed, XlsxBook.Money); ov.Set(r, 12, p.ExtraDeduct, XlsxBook.Money); ov.Set(r, 13, p.Net, XlsxBook.Money);
            ov.Set(r, 14, p.SalaryMissing ? "الراتب غير مسجل" : p.Note);
            r++;
        }
        ov.Set(r, 1, "الإجمالي", XlsxBook.Total); ov.Merge(r, 1, r, 2); ov.FillStyle(r, 1, 2, XlsxBook.Total);
        decimal S(Func<PayrollRow, decimal> f) => all.Sum(f);
        ov.Set(r, 3, S(p => p.Basic), XlsxBook.TotalMoney); ov.Set(r, 4, S(p => p.Allowances), XlsxBook.TotalMoney); ov.Set(r, 5, all.Sum(p => p.DaysAttended), XlsxBook.Total);
        ov.Set(r, 6, S(p => p.OtPay), XlsxBook.TotalMoney); ov.Set(r, 7, S(p => p.HolidayPay), XlsxBook.TotalMoney); ov.Set(r, 8, S(p => p.UnusedCash), XlsxBook.TotalMoney);
        ov.Set(r, 9, S(p => p.ExtraAdd), XlsxBook.TotalMoney); ov.Set(r, 10, S(p => p.DelayDed), XlsxBook.TotalMoney); ov.Set(r, 11, S(p => p.AbsDed), XlsxBook.TotalMoney);
        ov.Set(r, 12, S(p => p.ExtraDeduct), XlsxBook.TotalMoney); ov.Set(r, 13, S(p => p.Net), XlsxBook.TotalMoney);

        foreach (var p in all)
        {
            var sh = TitleBlock(b, $"{p.EmpId}-{p.Name}", d, "مفردات المرتب", $"{p.Name} | {p.Job} | {Period(from, to)}", 14);
            int rr = 4;
            DayRows(sh, ref rr, p, true);
            rr += 1;
            void Line(string label, object val, bool bold = false)
            {
                sh.Set(rr, 1, label, bold ? XlsxBook.Total : XlsxBook.Cell); sh.Merge(rr, 1, rr, 3); sh.FillStyle(rr, 1, 3, bold ? XlsxBook.Total : XlsxBook.Cell);
                sh.Set(rr, 4, val, bold ? XlsxBook.TotalMoney : XlsxBook.Money); rr++;
            }
            Line("الراتب الأساسي", p.Basic); Line("البدلات", p.Allowances); Line("قيمة الإضافي", p.OtPay);
            Line($"تعويض العطلات الرسمية ({p.HolidayWorked.Count} يوم)", p.HolidayPay);
            Line($"بدل الإجازات غير المستغلة ({p.UnusedDays} يوم - {(p.UnusedChoice == "cash" ? "صرف" : p.UnusedChoice == "carry" ? "ترحيل" : "بدون")})", p.UnusedCash);
            Line("إضافات أخرى", p.ExtraAdd); Line("خصم التأخير", -p.DelayDed); Line("خصم الغياب", -p.AbsDed); Line("خصومات أخرى", -p.ExtraDeduct);
            Line("صافي المرتب", p.Net, true);
            sh.Landscape = false;
        }
        return b;
    }

    public static XlsxBook Tips(AppData d, TipsDist t)
    {
        var b = new XlsxBook();
        var sh = TitleBlock(b, "توزيع التبس", d, "توزيع التبس", $"{Period(t.From, t.To)} | إجمالي المبلغ: {t.Total:0.##}", 6);
        string[] h = { "م", "الكود", "الاسم", "أيام الحضور", "النسبة", "المبلغ", "الحالة" };
        for (int i = 0; i < h.Length; i++) { sh.Set(4, i + 1, h[i], XlsxBook.Header); sh.Widths[i + 1] = i == 2 ? 26 : 13; }
        int r = 5, n = 1;
        foreach (var x in t.Rows)
        {
            sh.Set(r, 1, n++, XlsxBook.CellInt); sh.Set(r, 2, x.EmpId); sh.Set(r, 3, x.Name); sh.Set(r, 4, x.Days, XlsxBook.CellInt);
            sh.Set(r, 5, x.Excluded ? "مستبعد" : $"{x.Share * 100:0.00}%"); sh.Set(r, 6, x.Amount, XlsxBook.Money); sh.Set(r, 7, x.Excluded ? "مستبعد" : x.Paid ? "تم" : "لم يُصرف");
            r++;
        }
        sh.Set(r, 1, "الإجمالي", XlsxBook.Total); sh.Merge(r, 1, r, 3); sh.FillStyle(r, 1, 3, XlsxBook.Total);
        sh.Set(r, 4, t.Rows.Where(x => !x.Excluded).Sum(x => x.Days), XlsxBook.Total); sh.Set(r, 5, "100%", XlsxBook.Total);
        sh.Set(r, 6, t.Rows.Sum(x => x.Amount), XlsxBook.TotalMoney); sh.Set(r, 7, "", XlsxBook.Total);
        return b;
    }

    static string T12(string t)
    {
        var m = Engine.ParseMin(t); if (m == null) return t ?? "";
        int h = m.Value / 60, mi = m.Value % 60;
        return $"{(h % 12 == 0 ? 12 : h % 12)}:{mi:00} {(h < 12 ? "ص" : "م")}";
    }

    public static XlsxBook Schedule(AppData d, SchedIn s)
    {
        var b = new XlsxBook();
        var start = Engine.D(s.WeekStart) ?? DateOnly.FromDateTime(DateTime.Today);
        int cols = 3 + 14 + 1;
        var sh = TitleBlock(b, "جدول الشيفتات", d, "جدول الشيفتات الأسبوعي", $"من {start:dd/MM/yyyy} إلى {start.AddDays(6):dd/MM/yyyy}", cols);
        sh.Widths[1] = 9; sh.Widths[2] = 26; sh.Widths[3] = 18;
        sh.Set(4, 1, "الكود", XlsxBook.Header); sh.Merge(4, 1, 5, 1); sh.FillStyle(5, 1, 1, XlsxBook.Header);
        sh.Set(4, 2, "الاسم", XlsxBook.Header); sh.Merge(4, 2, 5, 2); sh.FillStyle(5, 2, 2, XlsxBook.Header);
        sh.Set(4, 3, "الوظيفة", XlsxBook.Header); sh.Merge(4, 3, 5, 3); sh.FillStyle(5, 3, 3, XlsxBook.Header);
        for (int i = 0; i < 7; i++)
        {
            int c = 4 + i * 2; var dd = start.AddDays(i);
            sh.Set(4, c, $"{Engine.DayName(dd)}  {dd:dd/MM}", XlsxBook.Header);
            sh.Merge(4, c, 4, c + 1); sh.FillStyle(4, c, c + 1, XlsxBook.Header);
            sh.Set(5, c, "حضور", XlsxBook.Sub); sh.Set(5, c + 1, "انصراف", XlsxBook.Sub);
            sh.Widths[c] = 12; sh.Widths[c + 1] = 12;
        }
        sh.Set(4, cols, "ملاحظات", XlsxBook.Header); sh.Merge(4, cols, 5, cols); sh.FillStyle(5, cols, cols, XlsxBook.Header); sh.Widths[cols] = 22;
        sh.Heights[4] = 30; sh.Heights[5] = 22; sh.FreezeRow = 5;

        var grid = Engine.BuildSchedule(d, start);
        int r = 6;
        foreach (var g in grid)
        {
            sh.Set(r, 1, g.Id, XlsxBook.CellInt); sh.Set(r, 2, g.Name, XlsxBook.Cell); sh.Set(r, 3, g.Job, XlsxBook.Cell);
            for (int i = 0; i < 7; i++)
            {
                int c = 4 + i * 2; var cell = g.Cells[i];
                if (cell.Off)
                {
                    sh.Set(r, c, "إجازة", XlsxBook.Off); sh.Set(r, c + 1, "إجازة", XlsxBook.Off);
                }
                else
                {
                    var st = cell.Over ? XlsxBook.Over : XlsxBook.Cell;
                    sh.Set(r, c, cell.In, st); sh.Set(r, c + 1, cell.Out, st);
                }
            }
            sh.Set(r, cols, "", XlsxBook.Cell);
            r++;
        }
        return b;
    }
}
