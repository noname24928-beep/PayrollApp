namespace PayrollApp;

public class Employee
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Branch { get; set; } = "";
    public string Dept { get; set; } = "";
    public string Job { get; set; } = "";
    public string HireDate { get; set; } = "";
    public decimal AnnualLeave { get; set; }      // رصيد الإجازات السنوية
    public decimal CompBalance { get; set; }      // رصيد الإجازات البديلة (عن العطلات الرسمية)
    public decimal CarryBalance { get; set; }     // الإجازات الأسبوعية المرحّلة
    public decimal BasicSalary { get; set; }
    public decimal Allowances { get; set; }
    public bool Female { get; set; }
    public string ShiftIn { get; set; } = "";
    public string ShiftOut { get; set; } = "";
    public string WeeklyOff { get; set; } = "";
    public bool Active { get; set; } = true;
    public string Notes { get; set; } = "";
    public bool Incomplete { get; set; }
    public bool InSchedule { get; set; } = true;   // يظهر في الجدول الأسبوعي
}

public class AttFile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Mime { get; set; } = "";
    public string At { get; set; } = "";
    public bool HasThumb { get; set; }                  // صورة مصغّرة متخزنة بجانب الملف
}

public class Att
{
    public List<AttFile> Files { get; set; } = new();     // مرفقات (روشتة، شهادة، أي ملف)
    public string Branch { get; set; } = "";             // الفرع اللي حضر فيه الموظف في اليوم ده
    public string Key { get; set; } = "";
    public string EmpId { get; set; } = "";
    public string EmpName { get; set; } = "";
    public string Job { get; set; } = "";
    public string Date { get; set; } = "";        // yyyy-MM-dd
    public string Holiday { get; set; } = "";
    public double BaseHours { get; set; } = 9;
    public string In { get; set; } = "";          // HH:mm
    public string Out { get; set; } = "";
    public string LeaveType { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool AbsPerm { get; set; }
    public bool AbsUnperm { get; set; }
    public bool NextDay { get; set; }
    public int ActualMin { get; set; }
    public int OtMin { get; set; }                // الإضافي الخام بالدقائق (قبل التقريب)
    public int DelayMin { get; set; }
    public string Deducted { get; set; } = "";    // "annual" / "comp" لو خُصم رصيد
    public string CreatedBy { get; set; } = "";
    public string CreatedAt { get; set; } = "";
}

public class ShiftCell
{
    public string Date { get; set; } = "";        // yyyy-MM-dd
    public string EmpId { get; set; } = "";
    public string In { get; set; } = "";
    public string Out { get; set; } = "";
    public bool Off { get; set; }
}

public class ChangeReq
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Details { get; set; } = "";
    public string By { get; set; } = "";
    public string At { get; set; } = "";
    public string Status { get; set; } = "جديد";     // جديد | قيد التنفيذ | تم | مرفوض
    public string Note { get; set; } = "";
    public string HandledBy { get; set; } = "";
    public string HandledAt { get; set; } = "";
}

public class UpdFile { public string Path { get; set; } = ""; public string Sha256 { get; set; } = ""; }
public class UpdateManifest { public string Version { get; set; } = ""; public List<UpdFile> Files { get; set; } = new(); }

public class Holiday { public string Date { get; set; } = ""; public string Name { get; set; } = ""; }

public class Settings
{
    public string CompanyName { get; set; } = "سابليكو";
    public int PayrollStartDay { get; set; } = 21;       // بداية الشهر المالي
    public double BaseHours { get; set; } = 9;           // ساعات اليوم الأساسية
    public double PayHoursPerDay { get; set; } = 9;      // الأجر اليومي ÷ هذا الرقم = أجر الساعة
    public int DaysInMonth { get; set; } = 30;
    public string OtRounding { get; set; } = "nearest15"; // none | nearest15 | up15 | down15
    public string DelayRounding { get; set; } = "none";
    public double OtMultiplier { get; set; } = 1.0;
    public double AbsPermDays { get; set; } = 1;         // خصم الغياب بإذن (أيام)
    public double AbsUnpermDays { get; set; } = 2;       // خصم الغياب بدون إذن (أيام)
    public int WeeklyOffPerPeriod { get; set; } = 4;
    public string DefaultHolidayChoice { get; set; } = "paid1";   // leave | paid1 | paid2
    public string DefaultUnusedChoice { get; set; } = "cash";     // cash | carry | none
    public string DefaultShiftIn { get; set; } = "09:00";
    public string DefaultShiftOut { get; set; } = "18:00";
    public string WomenShiftOut { get; set; } = "20:00";
    public string RadioUrl { get; set; } = "https://stream.radiojar.com/8s44vhq972uvw";
    public int AdhkarMinutes { get; set; } = 5;
    public string LockedUntil { get; set; } = "";        // لا يمكن تعديل الحضور حتى هذا التاريخ
    public int BackupKeep { get; set; } = 30;
    public string BackupFolder { get; set; } = "";            // مجلد النسخ (يتزامن مع Google Drive for Desktop)
    public List<string> AlertTimes { get; set; } = new() { "01:00", "10:00" };
    public bool AlertsOn { get; set; } = true;
    public int HolidaysYear { get; set; } = 0;
    public List<string> Branches { get; set; } = new();   // قايمة الفروع (تتضاف يدوياً)     // آخر سنة اتحدّثت فيها العطلات تلقائياً
    public List<string> Jobs { get; set; } = new() { "مدير فرع", "مدير تشغيل", "مسئول فرع", "شيفات", "مساعدين شيفات", "التصنيع", "الكاشير", "سائقين", "الاستيور" };
}

public class User
{
    public List<string> Perms { get; set; } = new();   // صلاحيات مخصصة (فاضية = حسب الصلاحية الأساسية)
    public string Branch { get; set; } = "";           // الفرع (فاضي = كل الفروع)
    public string Username { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "viewer";   // admin | accountant | entry | viewer
    public string Salt { get; set; } = "";
    public string Hash { get; set; } = "";
    public bool Active { get; set; } = true;
}

public class TipRow
{
    public string EmpId { get; set; } = "";
    public string Name { get; set; } = "";
    public int Days { get; set; }
    public bool Excluded { get; set; }
    public bool Paid { get; set; }
    public decimal Share { get; set; }
    public decimal Amount { get; set; }
}

public class TipsDist
{
    public string Id { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public decimal Total { get; set; }
    public decimal Unit { get; set; } = 1;
    public List<TipRow> Rows { get; set; } = new();
    public string CreatedBy { get; set; } = "";
    public string CreatedAt { get; set; } = "";
}

public class Eval
{
    public string Id { get; set; } = "";
    public string EmpId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Job { get; set; } = "";
    public string Date { get; set; } = "";
    public string Evaluator { get; set; } = "";
    public List<int> Scores { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public string Comment { get; set; } = "";
    public int Total { get; set; }
    public double Percent { get; set; }
    public string Grade { get; set; } = "";
}

public class Decision
{
    public string EmpId { get; set; } = "";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public Dictionary<string, string> HolidayChoices { get; set; } = new();
    public string UnusedChoice { get; set; } = "";
    public decimal BasicOverride { get; set; } = -1;
    public decimal AllowOverride { get; set; } = -1;
    public decimal ExtraAdd { get; set; }
    public decimal ExtraDeduct { get; set; }
    public string Note { get; set; } = "";
    public decimal AppliedComp { get; set; }
    public decimal AppliedCarry { get; set; }
    public string SavedBy { get; set; } = "";
    public string SavedAt { get; set; } = "";
}

public class AuditEntry
{
    public string At { get; set; } = "";
    public string User { get; set; } = "";
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
}

public class AppData
{
    public long Version { get; set; } = 0;
    public List<Employee> Employees { get; set; } = new();
    public List<Att> Attendance { get; set; } = new();
    public List<Holiday> Holidays { get; set; } = new();
    public List<ChangeReq> Changes { get; set; } = new();
    public Settings Settings { get; set; } = new();
    public List<User> Users { get; set; } = new();
    public List<TipsDist> Tips { get; set; } = new();
    public List<Eval> Evals { get; set; } = new();
    public List<Decision> Decisions { get; set; } = new();
    public List<ShiftCell> Shifts { get; set; } = new();
    public List<AuditEntry> Audit { get; set; } = new();
    public List<string> ImportNotes { get; set; } = new();
}

public static class LeaveTypes
{
    public const string Weekly = "إجازة أسبوعية";
    public const string Annual = "من رصيد الإجازات";
    public const string Sick = "إجازة مرضي";
    public const string Casual = "إجازة عارضة";
    public const string Public = "عطلة رسمية";
    public const string Comp = "إجازة بديلة";
    public static readonly string[] All = { Weekly, Annual, Sick, Casual, Public, Comp };
    public static string Normalize(string t)
    {
        t = (t ?? "").Trim();
        if (t == "" || t == "بدون إجازة" || t == "-" || t == "0" || t == "لا يوجد") return "";
        if (t.StartsWith("H ") || t.Contains("Public") || t.Contains("Holiday") || t.Contains("رسمية")) return Public;
        if (t.Contains("مرض")) return Sick;
        if (t.Contains("عارضة")) return Casual;
        if (t.Contains("أسبوعية") || t.Contains("اسبوعية")) return Weekly;
        if (t.Contains("بديلة") || t.Contains("بديل") || t.Contains("تعويض")) return Comp;
        if (t.Contains("رصيد") || t.Contains("سنوية")) return Annual;
        return t;
    }
}
