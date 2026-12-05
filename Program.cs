using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using PayrollApp;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 30L * 1024 * 1024);
string Arg(string name, string def) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
var port = int.Parse(Arg("--port", Environment.GetEnvironmentVariable("PAYROLL_PORT") ?? "5080"));
var dataDir = Arg("--data", Environment.GetEnvironmentVariable("PAYROLL_DATA") ?? Path.Combine(AppContext.BaseDirectory, "data"));
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Encoder = Store.Json.Encoder;
    o.SerializerOptions.PropertyNameCaseInsensitive = true;
});

var store = new Store(dataDir);
HolidayUpdater.Check(store);
Exports.AttachRoot = store.AttachDir;
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

// ---------------------------------------------------------------- المصادقة
app.Use(async (ctx, next) =>
{
    var p = ctx.Request.Path.Value ?? "";
    if (p.StartsWith("/api/") && p != "/api/status" && p != "/api/login" && p != "/api/setup")
    {
        var uname = Auth.Check(ctx.Request.Cookies["sid"]);
        var u = uname == null ? null : store.Read(d => d.Users.FirstOrDefault(x => x.Username == uname && x.Active));
        if (u == null) { ctx.Response.StatusCode = 401; await ctx.Response.WriteAsJsonAsync(new { error = "سجّل الدخول أولاً" }); return; }
        ctx.Items["u"] = u;
    }
    await next();
});

User Cur(HttpContext c) => (User)c.Items["u"];
bool SeesEmp(User u, Employee e) => u.Role == "admin" || string.IsNullOrEmpty(u.Branch) || e.Branch == u.Branch;
AppData Scope(AppData d, User u)
{
    if (u == null || u.Role == "admin" || string.IsNullOrEmpty(u.Branch)) return d;
    var ids = d.Employees.Where(e => e.Branch == u.Branch).Select(e => e.Id).ToHashSet();
    return new AppData
    {
        Version = d.Version, Settings = d.Settings, Holidays = d.Holidays, Users = d.Users, Audit = d.Audit, ImportNotes = d.ImportNotes,
        Employees = d.Employees.Where(e => ids.Contains(e.Id)).ToList(),
        Attendance = d.Attendance.Where(a => a.Branch == u.Branch).ToList(),
        Decisions = d.Decisions.Where(x => ids.Contains(x.EmpId)).ToList(),
        Shifts = d.Shifts.Where(x => ids.Contains(x.EmpId)).ToList(),
        Evals = d.Evals.Where(x => ids.Contains(x.EmpId)).ToList(),
        Tips = d.Tips
    };
}
T RS<T>(HttpContext c, Func<AppData, T> f) => store.Read(d => f(Scope(d, Cur(c))));
IResult Err(string msg, int code = 400) => Results.Json(new { error = msg }, statusCode: code);
RouteHandlerBuilder Req(RouteHandlerBuilder b, string perm) => b.AddEndpointFilter(async (ctx, next) =>
{
    var u = ctx.HttpContext.Items["u"] as User;
    if (u == null || !Auth.CanU(u, perm)) return Err("ليس لديك صلاحية لهذه العملية", 403);
    return await next(ctx);
});
bool Locked(AppData d, string date) => d.Settings.LockedUntil != "" && string.CompareOrdinal(date, d.Settings.LockedUntil) <= 0;
string Arabic2Latin(string s) { var sb = new System.Text.StringBuilder(); foreach (var ch in s ?? "") sb.Append(ch >= '٠' && ch <= '٩' ? (char)('0' + (ch - '٠')) : ch); return sb.ToString(); }

// ---------------------------------------------------------------- الحالة والدخول
app.MapGet("/api/status", () => store.Read(d => new { setupNeeded = d.Users.Count == 0, company = d.Settings.CompanyName, version = "1.0" }));

app.MapPost("/api/setup", (UserIn u, HttpContext c) =>
{
    return store.Write(d =>
    {
        if (d.Users.Count > 0) return Err("تم الإعداد من قبل", 409);
        if (string.IsNullOrWhiteSpace(u.Username) || (u.Password ?? "").Length < 6) return Err("اسم المستخدم مطلوب وكلمة السر 6 أحرف على الأقل");
        var (salt, hash) = Auth.Hash(u.Password);
        d.Users.Add(new User { Username = u.Username.Trim(), Name = string.IsNullOrWhiteSpace(u.Name) ? u.Username : u.Name.Trim(), Role = "admin", Salt = salt, Hash = hash });
        store.Audit(u.Username, "إنشاء المدير", "");
        var sid = Auth.NewSession(u.Username.Trim());
        c.Response.Cookies.Append("sid", sid, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromHours(12) });
        return Results.Ok(new { ok = true });
    });
});

app.MapPost("/api/login", (LoginIn l, HttpContext c) =>
{
    if (string.IsNullOrWhiteSpace(l.Username)) return Err("اكتب اسم المستخدم");
    if (Auth.Locked(l.Username)) return Err("محاولات كثيرة خاطئة، حاول بعد 5 دقائق", 429);
    var u = store.Read(d => d.Users.FirstOrDefault(x => x.Username.Equals(l.Username.Trim(), StringComparison.OrdinalIgnoreCase) && x.Active));
    if (u == null || !Auth.Verify(l.Password ?? "", u.Salt, u.Hash))
    {
        Auth.Fail(l.Username); store.Audit(l.Username, "محاولة دخول فاشلة", c.Connection.RemoteIpAddress?.ToString() ?? "");
        return Err("اسم المستخدم أو كلمة السر غير صحيحة", 401);
    }
    Auth.Ok(l.Username);
    var sid = Auth.NewSession(u.Username);
    c.Response.Cookies.Append("sid", sid, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, MaxAge = TimeSpan.FromHours(12) });
    store.Audit(u.Username, "تسجيل دخول", c.Connection.RemoteIpAddress?.ToString() ?? "");
    return Results.Ok(new { ok = true });
});

app.MapPost("/api/logout", (HttpContext c) => { var s = c.Request.Cookies["sid"]; if (s != null) Auth.Sessions.TryRemove(s, out _); c.Response.Cookies.Delete("sid"); return Results.Ok(); });

app.MapGet("/api/bootstrap", (HttpContext c) =>
{
    var u = Cur(c);
    return store.Read(d => new
    {
        user = new { u.Username, u.Name, u.Role, perms = u.Perms.Count > 0 ? u.Perms.ToArray() : Auth.Roles[u.Role], branch = u.Branch },
        settings = d.Settings,
        holidays = d.Holidays.OrderBy(h => h.Date),
        leaveTypes = LeaveTypes.All,
        importNotes = d.ImportNotes,
        cycle = Engine.Cycle(d.Settings, DateOnly.FromDateTime(DateTime.Today)),
        today = DateTime.Today.ToString("yyyy-MM-dd")
    });
});

// ---------------------------------------------------------------- الإعدادات والعطلات
app.MapPut("/api/settings", (Settings s, HttpContext c) =>
{
    if (s.DaysInMonth < 28 || s.DaysInMonth > 31) return Err("أيام الشهر بين 28 و31");
    if (s.PayHoursPerDay <= 0 || s.BaseHours <= 0) return Err("ساعات اليوم يجب أن تكون أكبر من صفر");
    if (s.PayrollStartDay < 1 || s.PayrollStartDay > 28) return Err("بداية الشهر المالي بين 1 و28");
    if (!new[] { "none", "nearest15", "up15", "down15" }.Contains(s.OtRounding) || !new[] { "none", "nearest15", "up15", "down15" }.Contains(s.DelayRounding)) return Err("طريقة التقريب غير صحيحة");
    if (s.Jobs == null || s.Jobs.Count == 0) s.Jobs = new Settings().Jobs;
    store.Write(d => { d.Settings = s; });
    store.Audit(Cur(c).Username, "تعديل الإعدادات", "");
    store.Save();
    return Results.Ok(s);
}).AddEndpointFilter(async (ctx, next) => Auth.CanU((User)ctx.HttpContext.Items["u"], "*") ? await next(ctx) : Err("للمدير فقط", 403));

app.MapPut("/api/holidays", (List<Holiday> list, HttpContext c) =>
{
    var clean = list.Where(h => Engine.D(h.Date) != null && !string.IsNullOrWhiteSpace(h.Name))
        .GroupBy(h => h.Date).Select(g => new Holiday { Date = g.Key, Name = g.Last().Name.Trim() }).OrderBy(h => h.Date).ToList();
    store.Write(d => d.Holidays = clean);
    store.Audit(Cur(c).Username, "تعديل العطلات", $"{clean.Count} عطلة");
    store.Save();
    return Results.Ok(clean);
}).AddEndpointFilter(async (ctx, next) => Auth.CanU((User)ctx.HttpContext.Items["u"], "*") ? await next(ctx) : Err("للمدير فقط", 403));

app.MapGet("/api/holiday", (string date) => store.Read(d => Engine.HolidayName(d, date, out var n) ? new { name = n } : new { name = "" }));

// ---------------------------------------------------------------- الموظفون
Employee Strip(Employee e, bool salary)
{
    if (salary) return e;
    var c = JsonSerializer.Deserialize<Employee>(JsonSerializer.Serialize(e, Store.Json), Store.Json);
    c.BasicSalary = 0; c.Allowances = 0; return c;
}

app.MapGet("/api/employees", (HttpContext c) =>
{
    var can = Auth.CanU(Cur(c), "salary");
    return RS(c, d => d.Employees.OrderBy(e => int.TryParse(e.Id, out var n) ? n : 9999).ThenBy(e => e.Id).Select(e => Strip(e, can)).ToList());
});

app.MapGet("/api/employee-info/{id}", (string id, HttpContext c) => RS(c, d =>
{
    var e = d.Employees.FirstOrDefault(x => x.Id == id);
    var last = d.Attendance.Where(a => a.EmpId == id).Select(a => a.Date).DefaultIfEmpty("").Max();
    return e == null ? null : new { e.Id, e.Name, e.Job, e.AnnualLeave, e.CompBalance, e.CarryBalance, lastDate = last };
}));

void FillEmp(Employee dst, Employee src, bool salary)
{
    dst.Name = (src.Name ?? "").Trim(); dst.Phone = Arabic2Latin(src.Phone ?? "").Trim(); dst.Branch = (src.Branch ?? "").Trim();
    dst.Dept = (src.Dept ?? "").Trim(); dst.Job = (src.Job ?? "").Trim(); dst.HireDate = Engine.D(src.HireDate) != null ? src.HireDate : "";
    dst.AnnualLeave = src.AnnualLeave; dst.CompBalance = src.CompBalance; dst.CarryBalance = src.CarryBalance;
    dst.Female = src.Female; dst.ShiftIn = src.ShiftIn ?? ""; dst.ShiftOut = src.ShiftOut ?? ""; dst.WeeklyOff = src.WeeklyOff ?? "";
    dst.Active = src.Active; dst.Notes = src.Notes ?? ""; dst.Incomplete = src.Incomplete;
    if (salary) { dst.BasicSalary = Math.Max(0, src.BasicSalary); dst.Allowances = Math.Max(0, src.Allowances); }
}

Req(app.MapPost("/api/employees", (Employee e, HttpContext c) =>
{
    e.Id = Arabic2Latin(e.Id ?? "").Trim();
    if (e.Id == "" || string.IsNullOrWhiteSpace(e.Name)) return Err("كود الموظف واسمه مطلوبان");
    return store.Write(d =>
    {
        var ex = d.Employees.FirstOrDefault(x => x.Id == e.Id);
        if (ex != null) return Err($"هذا الكود مسجل مسبقاً باسم: {ex.Name}", 409);
        var n = new Employee { Id = e.Id };
        FillEmp(n, e, Auth.CanU(Cur(c), "salary"));
        if (Cur(c).Role != "admin" && !string.IsNullOrEmpty(Cur(c).Branch)) n.Branch = Cur(c).Branch;
        n.Incomplete = false;
        d.Employees.Add(n);
        store.Audit(Cur(c).Username, "إضافة موظف", $"{n.Id} - {n.Name}");
        return Results.Ok(n);
    });
}), "employees.write");

Req(app.MapPut("/api/employees/{id}", (string id, Employee e, HttpContext c) => store.Write(d =>
{
    var ex = d.Employees.FirstOrDefault(x => x.Id == id);
    if (ex == null) return Err("الموظف غير موجود", 404);
    if (string.IsNullOrWhiteSpace(e.Name)) return Err("الاسم مطلوب");
    var oldName = ex.Name;
    if (!SeesEmp(Cur(c), ex)) return Err("هذا الموظف في فرع آخر", 403);
    FillEmp(ex, e, Auth.CanU(Cur(c), "salary"));
    if (Cur(c).Role != "admin" && !string.IsNullOrEmpty(Cur(c).Branch)) ex.Branch = Cur(c).Branch;
    if (oldName != ex.Name) foreach (var a in d.Attendance.Where(a => a.EmpId == id)) a.EmpName = ex.Name;
    foreach (var a in d.Attendance.Where(a => a.EmpId == id)) a.Job = ex.Job;
    store.Audit(Cur(c).Username, "تعديل موظف", $"{id} - {ex.Name}");
    return Results.Ok(ex);
})), "employees.write");

Req(app.MapDelete("/api/employees/{id}", (string id, bool? force, HttpContext c) => store.Write(d =>
{
    var ex = d.Employees.FirstOrDefault(x => x.Id == id);
    if (ex == null) return Err("الموظف غير موجود", 404);
    int recs = d.Attendance.Count(a => a.EmpId == id);
    if (recs > 0 && force != true)
        return Err($"للموظف {recs} سجل حضور. اختاري الحذف الكامل (مع سجلاته) أو عطّليه بدل الحذف.", 409);
    if (force == true)
    {
        d.Attendance.RemoveAll(a => a.EmpId == id);
        d.Decisions.RemoveAll(x => x.EmpId == id);
        d.Shifts.RemoveAll(x => x.EmpId == id);
    }
    d.Employees.Remove(ex);
    store.Audit(Cur(c).Username, "حذف موظف" + (force == true ? " (مع سجلاته)" : ""), $"{id} - {ex.Name}");
    return Results.Ok(new { deleted = recs });
})), "employees.delete");

Req(app.MapPut("/api/schedule/visibility", (VisIn v, HttpContext c) => store.Write(d =>
{
    var e = d.Employees.FirstOrDefault(x => x.Id == v.EmpId);
    if (e == null) return Err("الموظف غير موجود", 404);
    e.InSchedule = v.Show;
    store.Audit(Cur(c).Username, v.Show ? "إظهار موظف في الجدول" : "إخفاء موظف من الجدول", $"{e.Id} - {e.Name}");
    return Results.Ok(new { e.Id, e.InSchedule });
})), "schedule.write");

// ---------------------------------------------------------------- الحضور
string ApplyLeave(AppData d, Att a)
{
    a.Deducted = "";
    var e = d.Employees.FirstOrDefault(x => x.Id == a.EmpId);
    if (e == null) return "";
    if (Engine.Classify(a, out var cat) != Kind.Leave) return "";
    if (cat == LeaveTypes.Annual) { if (e.AnnualLeave > 0) { e.AnnualLeave -= 1; a.Deducted = "annual"; } else return "تنبيه: رصيد الإجازات السنوية للموظف صفر"; }
    else if (cat == LeaveTypes.Comp) { if (e.CompBalance > 0) { e.CompBalance -= 1; a.Deducted = "comp"; } else return "تنبيه: رصيد الإجازات البديلة للموظف صفر"; }
    return "";
}
void RevertLeave(AppData d, Att a)
{
    var e = d.Employees.FirstOrDefault(x => x.Id == a.EmpId);
    if (e != null) { if (a.Deducted == "annual") e.AnnualLeave += 1; else if (a.Deducted == "comp") e.CompBalance += 1; }
    a.Deducted = "";
}
string CheckAtt(AppData d, Att a)
{
    if (Engine.D(a.Date) == null) return "التاريخ غير صحيح";
    if (a.BaseHours <= 0 || a.BaseHours > 24) return "ساعات العمل الأساسية غير صحيحة";
    if (!string.IsNullOrWhiteSpace(a.In) && Engine.ParseMin(a.In) == null) return "وقت الحضور غير صحيح";
    if (!string.IsNullOrWhiteSpace(a.Out) && Engine.ParseMin(a.Out) == null) return "وقت الانصراف غير صحيح";
    if (Locked(d, a.Date)) return $"هذه الفترة مقفلة (حتى {d.Settings.LockedUntil}). اطلب من المدير فتحها.";
    return "";
}
void NormAtt(Att a)
{
    a.LeaveType = LeaveTypes.Normalize(a.LeaveType);
    a.In = Engine.Hm(Engine.ParseMin(a.In)); a.Out = Engine.Hm(Engine.ParseMin(a.Out));
    a.Notes = (a.Notes ?? "").Trim();
    if (a.NextDay && a.In != "" && a.Out != "" && !a.Notes.Contains("انصراف ثاني يوم"))
    {
        var nd = Engine.D(a.Date)?.AddDays(1);
        a.Notes = (a.Notes == "" ? "" : a.Notes + " - ") + $"[انصراف ثاني يوم: {Engine.S(nd.Value)}]";
    }
    if (!a.NextDay) a.Notes = System.Text.RegularExpressions.Regex.Replace(a.Notes, @"\s*-?\s*\[انصراف ثاني يوم[^\]]*\]", "").Trim();
    Engine.Recalc(a);
}

app.MapGet("/api/attendance", (string emp, string from, string to, int? limit, HttpContext c) => RS(c, d =>
    Engine.Filter(d, emp, from, to).OrderByDescending(a => a.Date).ThenBy(a => a.EmpId).Take(limit ?? 1000).ToList()));

Req(app.MapPost("/api/attendance", (Att a, bool? sync, HttpContext c) => store.Write(d =>
{
    var e = d.Employees.FirstOrDefault(x => x.Id == (a.EmpId ?? "").Trim());
    if (e == null) return Err("اختر موظفاً صحيحاً");
    if (!SeesEmp(Cur(c), e)) return Err("هذا الموظف في فرع آخر", 403);
    a.EmpId = e.Id; a.EmpName = e.Name; a.Job = e.Job;
    a.Branch = string.IsNullOrWhiteSpace(a.Branch) ? e.Branch : a.Branch.Trim();
    if (Cur(c).Role != "admin" && !string.IsNullOrEmpty(Cur(c).Branch)) a.Branch = Cur(c).Branch;
    var m = CheckAtt(d, a); if (m != "") return Err(m);
    var dup = d.Attendance.FirstOrDefault(x => x.EmpId == a.EmpId && x.Date == a.Date);
    if (dup != null)
    {
        // مزامنة من الموبايل بحساب مدير: التعديل يتطبق على السجل الموجود بدل ما يترفض
        if (sync == true && Cur(c).Role == "admin")
        {
            RevertLeave(d, dup);
            dup.BaseHours = a.BaseHours; dup.In = a.In; dup.Out = a.Out; dup.LeaveType = a.LeaveType; dup.Notes = a.Notes;
            dup.AbsPerm = a.AbsPerm; dup.AbsUnperm = a.AbsUnperm; dup.NextDay = a.NextDay; dup.Holiday = a.Holiday;
            NormAtt(dup);
            var w2 = ApplyLeave(d, dup);
            store.Audit(Cur(c).Username, "تعديل حضور (مزامنة)", $"{dup.EmpId} - {dup.EmpName} - {dup.Date}");
            return Results.Ok(new { record = dup, warning = w2, balance = new { e.AnnualLeave, e.CompBalance } });
        }
        return Err($"هذا الموظف مسجل بالفعل في {a.Date} ولا يمكن تكراره. استخدم تعديل الحضور.", 409);
    }
    a.Key = Guid.NewGuid().ToString("N");
    if (string.IsNullOrWhiteSpace(a.Holiday) && Engine.HolidayName(d, a.Date, out var hn)) a.Holiday = hn;
    NormAtt(a);
    var warn = ApplyLeave(d, a);
    a.CreatedBy = Cur(c).Username; a.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    d.Attendance.Add(a);
    store.Audit(Cur(c).Username, "تسجيل حضور", $"{e.Id} - {e.Name} - {a.Date}");
    return Results.Ok(new { record = a, warning = warn, balance = new { e.AnnualLeave, e.CompBalance } });
})), "attendance.write");

Req(app.MapPut("/api/attendance/{key}", (string key, Att n, bool? sync, HttpContext c) => store.Write(d =>
{
    var a = d.Attendance.FirstOrDefault(x => x.Key == key);
    if (a == null) return sync == true ? Results.Ok() : Err("السجل غير موجود", 404);
    if (Cur(c).Role != "admin" && !string.IsNullOrEmpty(Cur(c).Branch) && a.Branch != Cur(c).Branch) return Err("هذا السجل في فرع آخر", 403);
    if (Locked(d, a.Date)) return Err($"هذه الفترة مقفلة (حتى {d.Settings.LockedUntil}).", 403);
    RevertLeave(d, a);
    a.Date = string.IsNullOrWhiteSpace(n.Date) ? a.Date : n.Date;
    var m = CheckAtt(d, new Att { Date = a.Date, BaseHours = n.BaseHours, In = n.In, Out = n.Out });
    if (m != "") return Err(m);
    if (d.Attendance.Any(x => x.Key != key && x.EmpId == a.EmpId && x.Date == a.Date)) return Err("يوجد سجل آخر لنفس الموظف في هذا التاريخ", 409);
    a.BaseHours = n.BaseHours; a.In = n.In; a.Out = n.Out; a.LeaveType = n.LeaveType; a.Notes = n.Notes;
    if (!string.IsNullOrWhiteSpace(n.Branch)) a.Branch = n.Branch.Trim();
    a.AbsPerm = n.AbsPerm; a.AbsUnperm = n.AbsUnperm; a.NextDay = n.NextDay; a.Holiday = n.Holiday ?? a.Holiday;
    NormAtt(a);
    var warn = ApplyLeave(d, a);
    store.Audit(Cur(c).Username, "تعديل حضور", $"{a.EmpId} - {a.EmpName} - {a.Date}");
    return Results.Ok(new { record = a, warning = warn });
})), "attendance.write");

Req(app.MapDelete("/api/attendance/{key}", (string key, bool? sync, HttpContext c) => store.Write(d =>
{
    var a = d.Attendance.FirstOrDefault(x => x.Key == key);
    if (a == null) return sync == true ? Results.Ok() : Err("السجل غير موجود", 404);
    if (Cur(c).Role != "admin" && !string.IsNullOrEmpty(Cur(c).Branch) && a.Branch != Cur(c).Branch) return Err("هذا السجل في فرع آخر", 403);
    if (Locked(d, a.Date)) return Err($"هذه الفترة مقفلة (حتى {d.Settings.LockedUntil}).", 403);
    RevertLeave(d, a);
    d.Attendance.Remove(a);
    try { var ad = Path.Combine(store.AttachDir, key); if (Directory.Exists(ad)) Directory.Delete(ad, true); } catch { }
    store.Audit(Cur(c).Username, "حذف حضور", $"{a.EmpId} - {a.EmpName} - {a.Date}");
    return Results.Ok();
})), "attendance.delete");

Req(app.MapPost("/api/attendance/clear", (ClearIn b, HttpContext c) =>
{
    store.Backup("before-clear");
    return store.Write(d =>
    {
        int n;
        if (b.Mode == "all") { n = d.Attendance.Count(a => !Locked(d, a.Date)); d.Attendance.RemoveAll(a => !Locked(d, a.Date)); }
        else
        {
            if (b.Month < 1 || b.Month > 12 || b.Year < 2000) return Err("اختر الشهر والسنة");
            var pre = $"{b.Year:0000}-{b.Month:00}-";
            n = d.Attendance.Count(a => a.Date.StartsWith(pre) && !Locked(d, a.Date)); d.Attendance.RemoveAll(a => a.Date.StartsWith(pre) && !Locked(d, a.Date));
        }
        store.Audit(Cur(c).Username, "مسح بيانات الحضور", $"{b.Mode} {b.Year}-{b.Month} ({n} سجل)");
        return Results.Ok(new { deleted = n });
    });
}), "*");

// ---------------------------------------------------------------- التقارير
app.MapGet("/api/report/summary", (string emp, string from, string to, HttpContext c) => RS(c, d =>
{
    var rows = Engine.Summary(d, emp, from, to);
    return new { rows, from, to };
}));

app.MapGet("/api/report/detail", (string emp, string from, string to, HttpContext c) =>
{
    var can = Auth.CanU(Cur(c), "salary");
    return RS(c, d =>
    {
        var ids = Engine.Filter(d, emp, from, to).Select(a => a.EmpId).Distinct().ToList();
        var list = ids.Select(id =>
        {
            var e = d.Employees.FirstOrDefault(x => x.Id == id) ?? new Employee { Id = id, Name = id };
            var p = Engine.Payroll(d, e, from ?? "0000-01-01", to ?? "9999-12-31");
            return new { emp = new { e.Id, e.Name, e.Job }, p.DaysAttended, p.OtMin, p.DelayMin, p.Weekly, p.Annual, p.Sick, p.Casual, p.Public, p.Comp, p.PermAbs, p.UnpermAbs, rows = p.Rows };
        }).OrderBy(x => int.TryParse(x.emp.Id, out var n) ? n : 9999).ToList();
        return new { list, from, to };
    });
});

Req(app.MapGet("/api/report/payroll", (string emp, string from, string to, HttpContext c) => RS(c, d =>
{
    if (Engine.D(from) == null || Engine.D(to) == null) return Results.BadRequest(new { error = "حدد بداية ونهاية الفترة" });
    var ids = Engine.Filter(d, emp, from, to).Select(a => a.EmpId).Distinct().ToList();
    var rows = ids.Select(id => Engine.Payroll(d, d.Employees.FirstOrDefault(x => x.Id == id) ?? new Employee { Id = id, Name = id }, from, to))
        .OrderBy(p => int.TryParse(p.EmpId, out var n) ? n : 9999).ToList();
    return Results.Ok(new { rows, from, to });
})), "salary");

Req(app.MapPut("/api/payroll/decision", (Decision dc, HttpContext c) => store.Write(d =>
{
    var e = d.Employees.FirstOrDefault(x => x.Id == dc.EmpId);
    if (e == null) return Err("الموظف غير موجود", 404);
    if (Engine.D(dc.From) == null || Engine.D(dc.To) == null) return Err("الفترة غير صحيحة");
    var old = d.Decisions.FirstOrDefault(x => x.EmpId == dc.EmpId && x.From == dc.From && x.To == dc.To);
    if (old != null) d.Decisions.Remove(old);
    dc.SavedBy = Cur(c).Username; dc.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    d.Decisions.Add(dc);
    var p = Engine.Payroll(d, e, dc.From, dc.To);
    dc.AppliedComp = p.HolidayLeaveDays; dc.AppliedCarry = p.UnusedCarry;
    e.CompBalance += dc.AppliedComp - (old?.AppliedComp ?? 0);
    e.CarryBalance += dc.AppliedCarry - (old?.AppliedCarry ?? 0);
    store.Audit(Cur(c).Username, "حفظ قرارات المرتب", $"{e.Id} - {e.Name} ({dc.From} → {dc.To})");
    return Results.Ok(new { payroll = p, balances = new { e.CompBalance, e.CarryBalance, e.AnnualLeave } });
})), "payroll");

// ---------------------------------------------------------------- التبس
app.MapPost("/api/tips/calc", (TipsCalcIn t) => store.Read(d =>
{
    if (Engine.D(t.From) == null || Engine.D(t.To) == null) return Results.BadRequest(new { error = "حدد الفترة" });
    var rows = Engine.TipsDays(d, t.From, t.To);
    foreach (var r in rows) r.Excluded = t.Excluded != null && t.Excluded.Contains(r.EmpId);
    Engine.TipsAmounts(rows, t.Total, t.Unit);
    return Results.Ok(new { rows });
}));

app.MapPost("/api/tips/recompute", (TipsRecIn t) =>
{
    Engine.TipsAmounts(t.Rows, t.Total, t.Unit);
    return Results.Ok(new { rows = t.Rows });
});

Req(app.MapPost("/api/tips", (TipsDist t, HttpContext c) => store.Write(d =>
{
    if (Engine.D(t.From) == null || Engine.D(t.To) == null) return Err("حدد الفترة");
    if (t.Total <= 0) return Err("اكتب مبلغ التبس");
    Engine.TipsAmounts(t.Rows, t.Total, t.Unit);
    t.Id = Guid.NewGuid().ToString("N"); t.CreatedBy = Cur(c).Username; t.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    d.Tips.Add(t);
    store.Audit(Cur(c).Username, "حفظ توزيع التبس", $"{t.From} → {t.To} = {t.Total}");
    return Results.Ok(t);
})), "tips.write");

app.MapGet("/api/tips", () => store.Read(d => d.Tips.OrderByDescending(t => t.To).ToList()));

Req(app.MapPut("/api/tips/{id}/paid", (string id, PaidIn p) => store.Write(d =>
{
    var t = d.Tips.FirstOrDefault(x => x.Id == id); var r = t?.Rows.FirstOrDefault(x => x.EmpId == p.EmpId);
    if (r == null) return Err("غير موجود", 404);
    r.Paid = p.Paid; return Results.Ok(t);
})), "tips.write");

Req(app.MapDelete("/api/tips/{id}", (string id, HttpContext c) => store.Write(d =>
{
    var t = d.Tips.FirstOrDefault(x => x.Id == id); if (t == null) return Err("غير موجود", 404);
    d.Tips.Remove(t); store.Audit(Cur(c).Username, "حذف توزيع تبس", $"{t.From} → {t.To}"); return Results.Ok();
})), "tips.write");

// ---------------------------------------------------------------- جدول الشيفتات
app.MapPost("/api/schedule", (SchedIn s, HttpContext c) => RS(c, d =>
{
    var start = Engine.D(s.WeekStart);
    if (start == null) return Results.BadRequest(new { error = "حدد تاريخ بداية الأسبوع" });
    var days = Enumerable.Range(0, 7).Select(i => start.Value.AddDays(i)).Select(x => new { date = Engine.S(x), name = Engine.DayName(x) }).ToList();
    var grid = Engine.BuildSchedule(d, start.Value);
    return Results.Ok(new
    {
        days,
        rows = grid.Select(r => new
        {
            id = r.Id, name = r.Name, job = r.Job,
            cells = r.Cells.Select(c => new { date = c.Date, off = c.Off, @in = c.In, @out = c.Out, over = c.Over }).ToList()
        }).ToList()
    });
}));

Req(app.MapPut("/api/schedule/cell", (ShiftCellIn b, HttpContext c) => store.Write(d =>
{
    if (Engine.D(b.Date) == null) return Err("التاريخ غير صحيح");
    var e = d.Employees.FirstOrDefault(x => x.Id == b.EmpId);
    if (e == null) return Err("الموظف غير موجود", 404);
    var inT = (b.In ?? "").Trim(); var outT = (b.Out ?? "").Trim();
    if (!b.Reset && !b.Off)
    {
        if (inT != "" && Engine.ParseMin(inT) == null) return Err("وقت الحضور غير صحيح");
        if (outT != "" && Engine.ParseMin(outT) == null) return Err("وقت الانصراف غير صحيح");
    }
    d.Shifts.RemoveAll(x => x.EmpId == b.EmpId && x.Date == b.Date);
    if (!b.Reset)
        d.Shifts.Add(new ShiftCell { Date = b.Date, EmpId = b.EmpId, Off = b.Off, In = Engine.Hm(Engine.ParseMin(inT)), Out = Engine.Hm(Engine.ParseMin(outT)) });
    store.Audit(Cur(c).Username, b.Reset ? "استعادة شيفت اليوم" : "تعديل شيفت يوم", $"{b.EmpId} - {e.Name} - {b.Date}");
    return Results.Ok();
})), "schedule.write");

Req(app.MapPost("/api/schedule/defaults", (List<SchedRow> rows, HttpContext c) => store.Write(d =>
{
    foreach (var r in rows)
    {
        var e = d.Employees.FirstOrDefault(x => x.Id == r.EmpId); if (e == null) continue;
        e.WeeklyOff = r.OffDay ?? ""; e.ShiftIn = r.In ?? ""; e.ShiftOut = r.Out ?? "";
    }
    store.Audit(Cur(c).Username, "حفظ إعدادات الشيفتات", $"{rows.Count} موظف");
    return Results.Ok();
})), "schedule.write");

// ---------------------------------------------------------------- التقييم
app.MapGet("/api/evals", () => store.Read(d => d.Evals.OrderByDescending(e => e.Date).ToList()));

Req(app.MapPost("/api/evals", (Eval e, HttpContext c) => store.Write(d =>
{
    var emp = d.Employees.FirstOrDefault(x => x.Id == e.EmpId);
    if (emp == null) return Err("اختر الموظف");
    if (e.Scores == null || e.Scores.Count != 14 || e.Scores.Any(s => s < 0 || s > 5)) return Err("الدرجات من 0 إلى 5 لكل البنود الـ14");
    e.Id = Guid.NewGuid().ToString("N"); e.Name = emp.Name; e.Job = emp.Job;
    e.Total = e.Scores.Sum(); e.Percent = e.Total / 70.0; e.Grade = Engine.Grade(e.Percent);
    if (Engine.D(e.Date) == null) e.Date = DateTime.Today.ToString("yyyy-MM-dd");
    d.Evals.Add(e);
    store.Audit(Cur(c).Username, "تقييم موظف", $"{emp.Id} - {emp.Name} = {e.Total}/70");
    return Results.Ok(e);
})), "eval.write");

Req(app.MapDelete("/api/evals/{id}", (string id, HttpContext c) => store.Write(d =>
{
    var e = d.Evals.FirstOrDefault(x => x.Id == id); if (e == null) return Err("غير موجود", 404);
    d.Evals.Remove(e); store.Audit(Cur(c).Username, "حذف تقييم", e.Name); return Results.Ok();
})), "*");

// ---------------------------------------------------------------- المستخدمون / السجل / النسخ الاحتياطي
Req(app.MapGet("/api/users", () => store.Read(d => d.Users.Select(u => new { u.Username, u.Name, u.Role, u.Active, u.Branch, u.Perms }).ToList())), "*");

Req(app.MapPost("/api/users", (UserIn u, HttpContext c) => store.Write(d =>
{
    if (string.IsNullOrWhiteSpace(u.Username) || (u.Password ?? "").Length < 6) return Err("اسم المستخدم مطلوب وكلمة السر 6 أحرف على الأقل");
    if (!Auth.Roles.ContainsKey(u.Role ?? "")) return Err("الصلاحية غير صحيحة");
    if (d.Users.Any(x => x.Username.Equals(u.Username.Trim(), StringComparison.OrdinalIgnoreCase))) return Err("اسم المستخدم موجود", 409);
    var (salt, hash) = Auth.Hash(u.Password);
    d.Users.Add(new User { Username = u.Username.Trim(), Name = string.IsNullOrWhiteSpace(u.Name) ? u.Username.Trim() : u.Name.Trim(), Role = u.Role, Perms = u.Perms ?? new(), Branch = u.Branch ?? "", Salt = salt, Hash = hash });
    store.Audit(Cur(c).Username, "إضافة مستخدم", $"{u.Username} ({u.Role})");
    return Results.Ok();
})), "*");

Req(app.MapPut("/api/users/{name}", (string name, UserIn u, HttpContext c) => store.Write(d =>
{
    var x = d.Users.FirstOrDefault(v => v.Username == name); if (x == null) return Err("غير موجود", 404);
    if (u.Role != null && !Auth.Roles.ContainsKey(u.Role)) return Err("الصلاحية غير صحيحة");
    var newRole = u.Role ?? x.Role; var newActive = u.Active ?? x.Active;
    if (x.Role == "admin" && (newRole != "admin" || !newActive) && d.Users.Count(v => v.Role == "admin" && v.Active) <= 1) return Err("لا يمكن إزالة آخر مدير");
    x.Role = newRole; x.Active = newActive;
    if (u.Perms != null) x.Perms = u.Perms;
    if (u.Branch != null) x.Branch = u.Branch; if (!string.IsNullOrWhiteSpace(u.Name)) x.Name = u.Name.Trim();
    if (!string.IsNullOrEmpty(u.Password)) { if (u.Password.Length < 6) return Err("كلمة السر 6 أحرف على الأقل"); (x.Salt, x.Hash) = Auth.Hash(u.Password); }
    store.Audit(Cur(c).Username, "تعديل مستخدم", name);
    return Results.Ok();
})), "*");

Req(app.MapDelete("/api/users/{name}", (string name, HttpContext c) => store.Write(d =>
{
    var x = d.Users.FirstOrDefault(v => v.Username == name); if (x == null) return Err("غير موجود", 404);
    if (x.Username == Cur(c).Username) return Err("لا يمكنك حذف نفسك");
    if (x.Role == "admin" && d.Users.Count(v => v.Role == "admin" && v.Active) <= 1) return Err("لا يمكن حذف آخر مدير");
    d.Users.Remove(x); store.Audit(Cur(c).Username, "حذف مستخدم", name); return Results.Ok();
})), "*");

app.MapPost("/api/password", (PassIn p, HttpContext c) => store.Write(d =>
{
    var u = d.Users.First(x => x.Username == Cur(c).Username);
    if (!Auth.Verify(p.Old ?? "", u.Salt, u.Hash)) return Err("كلمة السر الحالية غير صحيحة");
    if ((p.New ?? "").Length < 6) return Err("كلمة السر الجديدة 6 أحرف على الأقل");
    (u.Salt, u.Hash) = Auth.Hash(p.New); store.Audit(u.Username, "تغيير كلمة السر", ""); return Results.Ok();
}));

Req(app.MapGet("/api/audit", (int? limit) => store.Read(d => d.Audit.AsEnumerable().Reverse().Take(limit ?? 300).ToList())), "*");

Req(app.MapPost("/api/backup", (HttpContext c) => { var n = store.Backup("manual"); store.Audit(Cur(c).Username, "نسخة احتياطية", n); return Results.Ok(new { name = n }); }), "*");
Req(app.MapGet("/api/backups", () => store.Backups().Select(b => new { b.name, b.size, at = b.at.ToString("yyyy-MM-dd HH:mm") })), "*");
Req(app.MapGet("/api/backups/{name}", (string name) =>
{
    var p = store.BackupPath(name);
    return File.Exists(p) ? Results.File(p, "application/json", Path.GetFileName(p)) : Results.NotFound();
}), "*");
Req(app.MapPost("/api/import", async (HttpContext c) =>
{
    using var sr = new StreamReader(c.Request.Body);
    var n = store.Import(await sr.ReadToEndAsync(), Cur(c).Username);
    return Results.Ok(new { imported = n });
}), "*");

// ---------------------------------------------------------------- المزامنة مع الموبايل
app.MapGet("/api/sync/version", () => store.Read(d => new { version = d.Version }));

app.MapGet("/api/sync/snapshot", (HttpContext c) =>
{
    var canSal = Auth.CanU(Cur(c), "salary");
    return RS(c, d => new
    {
        version = d.Version,
        serverTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        employees = d.Employees.Select(e => Strip(e, canSal)).ToList(),
        attendance = d.Attendance,
        holidays = d.Holidays,
        settings = d.Settings,
        decisions = canSal ? d.Decisions : new List<Decision>(),
        shifts = d.Shifts,
        tips = d.Tips,
        evals = d.Evals,
        leaveTypes = LeaveTypes.All,
        canSalary = canSal
    });
});

// ---------------------------------------------------------------- رصيد الإجازات بالتفصيل
app.MapGet("/api/leave/{id}", (string id, HttpContext c) => RS(c, d =>
{
    var e = d.Employees.FirstOrDefault(x => x.Id == id);
    if (e == null) return Results.NotFound();
    var mv = new List<(string date, object item)>();
    foreach (var a in d.Attendance.Where(a => a.EmpId == id && a.Deducted != ""))
        mv.Add((a.Date, new { date = a.Date, type = a.Deducted == "annual" ? "خصم من رصيد الإجازات السنوية" : "خصم من رصيد الإجازات البديلة", delta = -1, note = a.Notes }));
    foreach (var x in d.Decisions.Where(x => x.EmpId == id))
    {
        if (x.AppliedComp > 0) mv.Add((x.To, new { date = x.To, type = "إضافة إجازة بديلة (عن عطلة رسمية)", delta = (double)x.AppliedComp, note = x.Note }));
        if (x.AppliedCarry > 0) mv.Add((x.To, new { date = x.To, type = "ترحيل إجازات أسبوعية", delta = (double)x.AppliedCarry, note = x.Note }));
    }
    return Results.Ok(new { id = e.Id, name = e.Name, annual = e.AnnualLeave, comp = e.CompBalance, carry = e.CarryBalance,
        movements = mv.OrderByDescending(t => t.date).Select(t => t.item).ToList() });
}));

// ---------------------------------------------------------------- التصدير إلى إكسيل
IResult Xl(XlsxBook b, string name) => Results.File(b.ToBytes(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);

app.MapGet("/api/export/summary.xlsx", (string emp, string from, string to, HttpContext c) => RS(c, d => Xl(Exports.Summary(d, emp, from, to), $"Monthly_Summary_{DateTime.Now:yyyyMMdd_HHmm}.xlsx")));
app.MapGet("/api/export/detail.xlsx", (string emp, string from, string to, HttpContext c) => RS(c, d => Xl(Exports.Detail(d, emp, from, to), $"Attendance_Detail_{DateTime.Now:yyyyMMdd_HHmm}.xlsx")));
Req(app.MapGet("/api/export/payroll.xlsx", (string emp, string from, string to, HttpContext c) => RS(c, d => Xl(Exports.PayrollBook(d, emp, from, to), $"Payroll_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"))), "salary");
app.MapGet("/api/export/tips/{id}.xlsx", (string id) => store.Read(d =>
{
    var t = d.Tips.FirstOrDefault(x => x.Id == id);
    return t == null ? Results.NotFound() : Xl(Exports.Tips(d, t), $"Tips_{t.From}_{t.To}.xlsx");
}));
app.MapPost("/api/export/schedule.xlsx", (SchedIn s, HttpContext c) => RS(c, d => Xl(Exports.Schedule(d, s), $"Schedule_{s.WeekStart}.xlsx")));

// ---------------------------------------------------------------- فحص الأعطال (الكمبيوتر)
app.MapGet("/api/diagnostics", (HttpContext c) =>
{
    var list = new List<object>();
    void Add(string st, string title, string cause = "", string fix = "") => list.Add(new { status = st, title, cause, fix });
    long DirSize(string dir) => Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    try
    {
        var probe = Path.Combine(dataDir, ".probe");
        File.WriteAllText(probe, "ok"); File.Delete(probe);
        Add("ok", "ملف البيانات بيتكتب عادي");
    }
    catch (Exception e)
    {
        Add("fail", "البرنامج مش قادر يكتب في فولدر البيانات", e.Message, "شغّل البرنامج من فولدر على سطح المكتب أو المستندات، مش من Program Files");
    }

    try
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dataDir)) ?? "C:\\");
        var freeGb = drive.AvailableFreeSpace / 1073741824.0;
        if (freeGb < 1) Add("fail", "المساحة الفاضية على الهارد قليلة جداً", $"فاضل {freeGb:0.0} جيجا", "امسح ملفات أو فضّي مساحة عشان النسخ الاحتياطي ميفشلش");
        else if (freeGb < 5) Add("warn", "المساحة الفاضية على الهارد قليلة", $"فاضل {freeGb:0.0} جيجا", "راجع الملفات الكبيرة على الهارد");
        else Add("ok", "مساحة الهارد كويسة", $"فاضل {freeGb:0.0} جيجا");
    }
    catch { }

    var bf = store.Read(d => d.Settings.BackupFolder);
    if (string.IsNullOrWhiteSpace(bf)) Add("warn", "مجلد النسخ الاحتياطي مش متحدد", "النسخ بتتحفظ جوه البرنامج بس", "الإعدادات ← التنبيهات والنسخ الاحتياطي ← حط مسار مجلد جوه Google Drive for Desktop");
    else if (!Directory.Exists(bf)) Add("fail", "مجلد النسخ الاحتياطي مش موجود", bf, "اتأكد إن Google Drive for Desktop شغال، وإن المسار صح، أو اختار مجلد تاني");
    else Add("ok", "مجلد النسخ الاحتياطي موجود", bf);

    var last = new DirectoryInfo(Path.Combine(dataDir, "backups")).GetFiles("backup-*.json").OrderByDescending(f => f.CreationTime).FirstOrDefault();
    if (last == null) Add("warn", "مفيش نسخة احتياطية لسه", "", "اضغط «نسخة الآن» في الإعدادات");
    else if ((DateTime.Now - last.CreationTime).TotalHours > 30) Add("warn", "آخر نسخة احتياطية من أكتر من يوم", last.CreationTime.ToString("yyyy-MM-dd HH:mm"), "اتأكد إن البرنامج مفتوح عشان يعمل النسخة اليومية، أو اضغط «نسخة الآن»");
    else Add("ok", "النسخة الاحتياطية حديثة", last.CreationTime.ToString("yyyy-MM-dd HH:mm"));

    var hy = store.Read(d => d.Settings.HolidaysYear);
    if (hy < DateTime.Now.Year) Add("warn", "العطلات الرسمية متحدثتش للسنة دي", "", "الإعدادات ← العطلات الرسمية ← 🔄 حدّث العطلات");
    else Add("ok", "العطلات الرسمية محدّثة");

    var admins = store.Read(d => d.Users.Count(u => u.Active && u.Role == "admin"));
    if (admins == 0) Add("fail", "مفيش مدير نشط", "", "الدخول بمدير فعّال، أو أنشئ مستخدم مدير من تبويب المستخدمون");
    else Add("ok", "المدير متفعّل", $"عدد المديرين النشطين: {admins}");

    var attMb = DirSize(store.AttachDir) / 1048576.0;
    Add("ok", "المرفقات محفوظة", $"الحجم الكلي {attMb:0.0} ميجا");

    return Results.Ok(new { serverTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), checks = list });
});

// ---------------------------------------------------------------- مرفقات الحضور (روشتة، شهادة، أي ملف)
var MimeMap = new Dictionary<string, string>
{
    [".pdf"] = "application/pdf", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png", [".gif"] = "image/gif",
    [".webp"] = "image/webp", [".heic"] = "image/heic", [".doc"] = "application/msword",
    [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [".xls"] = "application/vnd.ms-excel",
    [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [".txt"] = "text/plain"
};
const long MaxFileBytes = 25L * 1024 * 1024;

app.MapPost("/api/attendance/{key}/files", async (string key, string name, string? id, HttpContext c) =>
{
    if (!Auth.CanU(Cur(c), "attendance.write")) return Err("ليس لديك صلاحية لهذه العملية", 403);
    var rec = store.Read(d => d.Attendance.FirstOrDefault(x => x.Key == key));
    if (rec == null) return Err("السجل غير موجود", 404);
    var ae = store.Read(d => d.Employees.FirstOrDefault(x => x.Id == rec.EmpId));
    if (ae != null && !SeesEmp(Cur(c), ae)) return Err("هذا السجل في فرع آخر", 403);
    if (c.Request.ContentLength is long cl && cl > MaxFileBytes) return Err("الملف أكبر من 25 ميجا", 413);
    using var ms = new MemoryStream();
    await c.Request.Body.CopyToAsync(ms);
    if (ms.Length == 0) return Err("الملف فاضي");
    if (ms.Length > MaxFileBytes) return Err("الملف أكبر من 25 ميجا", 413);
    var safe = new string((name ?? "").Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim();
    if (safe.Length == 0) safe = "ملف";
    var ext = Path.GetExtension(safe).ToLowerInvariant();
    var f = new AttFile
    {
        Id = (id != null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9]{6,24}$")) ? id : Guid.NewGuid().ToString("N")[..10], Name = safe, Size = ms.Length,
        Mime = MimeMap.TryGetValue(ext, out var mm) ? mm : "application/octet-stream",
        At = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
    };
    var dir = Path.Combine(store.AttachDir, key);
    Directory.CreateDirectory(dir);
    await File.WriteAllBytesAsync(Path.Combine(dir, f.Id + ext), ms.ToArray());
    store.Write(d => { var r = d.Attendance.FirstOrDefault(x => x.Key == key); if (r != null && !r.Files.Any(x => x.Id == f.Id)) r.Files.Add(f); });
    store.Audit(Cur(c).Username, "رفع مرفق", $"{rec.EmpName} - {rec.Date} - {safe}");
    return Results.Ok(f);
});

app.MapPost("/api/attendance/{key}/files/{fid}/thumb", async (string key, string fid, HttpContext c) =>
{
    if (!Auth.CanU(Cur(c), "attendance.write")) return Err("ليس لديك صلاحية لهذه العملية", 403);
    if (!System.Text.RegularExpressions.Regex.IsMatch(fid, "^[a-z0-9]{6,24}$")) return Err("معرف غير صالح");
    var rec = store.Read(d => d.Attendance.FirstOrDefault(x => x.Key == key));
    if (rec == null) return Err("السجل غير موجود", 404);
    using var ms = new MemoryStream();
    await c.Request.Body.CopyToAsync(ms);
    if (ms.Length == 0 || ms.Length > 2L * 1024 * 1024) return Err("الصورة المصغّرة غير صالحة");
    var dir = Path.Combine(store.AttachDir, key);
    Directory.CreateDirectory(dir);
    await File.WriteAllBytesAsync(Path.Combine(dir, fid + ".thumb.jpg"), ms.ToArray());
    store.Write(d => { var r = d.Attendance.FirstOrDefault(x => x.Key == key); var f = r?.Files.FirstOrDefault(x => x.Id == fid); if (f != null) f.HasThumb = true; });
    return Results.Ok();
});

app.MapGet("/api/attendance/{key}/files/{fid}", (string key, string fid, string? thumb, HttpContext c) =>
{
    var rec = store.Read(d => d.Attendance.FirstOrDefault(x => x.Key == key));
    if (rec == null) return Results.NotFound();
    var ae = store.Read(d => d.Employees.FirstOrDefault(x => x.Id == rec.EmpId));
    if (ae != null && !SeesEmp(Cur(c), ae)) return Err("هذا السجل في فرع آخر", 403);
    var f = rec.Files.FirstOrDefault(x => x.Id == fid);
    if (f == null) return Results.NotFound();
    if ((thumb == "1" || thumb == "true") && f.HasThumb)
    {
        var tp = Path.Combine(store.AttachDir, key, fid + ".thumb.jpg");
        if (File.Exists(tp)) return Results.File(tp, "image/jpeg");
    }
    var path = Path.Combine(store.AttachDir, key, fid + Path.GetExtension(f.Name).ToLowerInvariant());
    if (!File.Exists(path)) return Results.NotFound();
    return Results.File(path, f.Mime, f.Name);
});

Req(app.MapDelete("/api/attendance/{key}/files/{fid}", (string key, string fid, HttpContext c) => store.Write(d =>
{
    var r = d.Attendance.FirstOrDefault(x => x.Key == key);
    if (r == null) return Err("السجل غير موجود", 404);
    var f = r.Files.FirstOrDefault(x => x.Id == fid);
    if (f == null) return Err("الملف غير موجود", 404);
    try { var path = Path.Combine(store.AttachDir, key, fid + Path.GetExtension(f.Name).ToLowerInvariant()); if (File.Exists(path)) File.Delete(path); } catch { }
    try { var tp = Path.Combine(store.AttachDir, key, fid + ".thumb.jpg"); if (File.Exists(tp)) File.Delete(tp); } catch { }
    r.Files.Remove(f);
    store.Audit(Cur(c).Username, "حذف مرفق", $"{r.EmpName} - {r.Date} - {f.Name}");
    return Results.Ok();
})), "attendance.write");

// ---------------------------------------------------------------- طلبات التعديل على البرنامج
// المديرين ومدخلين البيانات يطلبوا، والمدير بس يوافق/يرفض/يعلّم إنه اتنفذ. التعديل نفسه مش بيتنفذ أوتوماتيك.
var changeStatuses = new[] { "جديد", "قيد التنفيذ", "تم", "مرفوض" };
Req(app.MapGet("/api/changes", (HttpContext c) => store.Read(d => d.Changes.OrderByDescending(x => x.At).ToList())), "changes.request");

Req(app.MapPost("/api/changes", (ChangeIn b, HttpContext c) => store.Write(d =>
{
    var title = (b.Title ?? "").Trim();
    if (title.Length < 3) return Err("اكتب عنوان واضح للطلب (3 حروف على الأقل)");
    var r = new ChangeReq
    {
        Id = Guid.NewGuid().ToString("N")[..8], Title = title.Length > 150 ? title[..150] : title,
        Details = (b.Details ?? "").Trim(), By = Cur(c).Username, At = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
    };
    d.Changes.Add(r);
    store.Audit(Cur(c).Username, "طلب تعديل جديد", r.Title);
    return Results.Ok(r);
})), "changes.request");

Req(app.MapPut("/api/changes/{id}", (string id, ChangeIn b, HttpContext c) => store.Write(d =>
{
    var r = d.Changes.FirstOrDefault(x => x.Id == id);
    if (r == null) return Err("الطلب غير موجود", 404);
    if (!changeStatuses.Contains(b.Status)) return Err("الحالة غير صحيحة");
    if (b.Status == "مرفوض" && string.IsNullOrWhiteSpace(b.Note)) return Err("اكتب سبب الرفض");
    r.Status = b.Status; r.Note = (b.Note ?? "").Trim();
    r.HandledBy = Cur(c).Username; r.HandledAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    store.Audit(Cur(c).Username, "تغيير حالة طلب التعديل", $"{r.Title} → {r.Status}");
    return Results.Ok(r);
})), "*");

// ---------------------------------------------------------------- تركيب التحديثات من داخل البرنامج (ويندوز)
var appDir = AppContext.BaseDirectory.TrimEnd('\\');
var updDir = Path.Combine(appDir, "update");
string CurVersion() { var vf = Path.Combine(updDir, "version.txt"); return File.Exists(vf) ? File.ReadAllText(vf).Trim() : "1.0"; }

app.MapGet("/api/update/info", (HttpContext c) =>
{
    if (Cur(c).Role != "admin") return Err("للمدير فقط", 403);
    var rf = Path.Combine(updDir, "result.txt");
    return Results.Ok(new { version = CurVersion(), lastResult = File.Exists(rf) ? File.ReadAllText(rf).Trim() : "" });
});

app.MapPost("/api/update/install", async (string name, HttpContext c) =>
{
    if (Cur(c).Role != "admin") return Err("التحديثات للمدير بس", 403);
    if (c.Request.ContentLength is long cl && cl > 200L * 1024 * 1024) return Err("ملف التحديث كبير جداً", 413);
    Directory.CreateDirectory(updDir);
    var incoming = Path.Combine(updDir, "incoming.zip");
    await using (var fs = File.Create(incoming)) await c.Request.Body.CopyToAsync(fs);
    var staging = Path.Combine(updDir, "staging");
    try
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(incoming);
        var me = zip.GetEntry("update.json") ?? throw new Exception("الملف مش فيه update.json");
        UpdateManifest man;
        using (var mr = new StreamReader(me.Open())) man = JsonSerializer.Deserialize<UpdateManifest>(mr.ReadToEnd(), Store.Json) ?? new UpdateManifest();
        if (string.IsNullOrWhiteSpace(man.Version) || man.Files.Count == 0) throw new Exception("ملف التحديث فاضي أو ناقص البيانات");
        foreach (var f in man.Files)
        {
            var p = (f.Path ?? "").Replace('/', '\\').TrimStart('\\');
            if (p.Length == 0 || p.Contains("..") || Path.IsPathRooted(p) || p.StartsWith("data\\", StringComparison.OrdinalIgnoreCase) || p.StartsWith("update\\", StringComparison.OrdinalIgnoreCase))
                throw new Exception($"مسار غير مسموح: {f.Path}");
        }

        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        foreach (var f in man.Files)
        {
            var p = f.Path.Replace('/', '\\').TrimStart('\\');
            var entry = zip.GetEntry(f.Path.Replace('\\', '/')) ?? throw new Exception($"الملف {f.Path} مش موجود في التحديث");
            var target = Path.Combine(staging, p);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var es = entry.Open()) using (var ts = File.Create(target)) await es.CopyToAsync(ts);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(target)));
            if (!string.Equals(hash, f.Sha256?.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new Exception($"بصمة الملف {f.Path} مش مطابقة، الملف اتعدّل أو اتنقل غلط");
        }

        store.Backup("before-update");
        var bak = Path.Combine(updDir, "backup");
        if (Directory.Exists(bak)) Directory.Delete(bak, true);
        Directory.CreateDirectory(bak);
        foreach (var f in man.Files)
        {
            var p = f.Path.Replace('/', '\\').TrimStart('\\');
            var src = Path.Combine(appDir, p);
            if (File.Exists(src)) { var dst = Path.Combine(bak, p); Directory.CreateDirectory(Path.GetDirectoryName(dst)!); File.Copy(src, dst, true); }
        }
        File.WriteAllText(Path.Combine(updDir, "pending.txt"), man.Version);
        store.Audit(Cur(c).Username, "تحديث البرنامج", $"الإصدار {man.Version} - {man.Files.Count} ملف");
    }
    catch (Exception e)
    {
        try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        return Err("التحديث اترفض: " + e.Message);
    }

    if (!OperatingSystem.IsWindows())
        return Results.Ok(new { staged = true, note = "اتجهز التحديث، والتركيب الفعلي بيتم على ويندوز" });

    var bat = Path.Combine(updDir, "apply.bat");
    var pid = Environment.ProcessId;
    File.WriteAllText(bat, "@echo off\r\n" +
        "chcp 65001 >nul\r\n" +
        $"set \"APP={appDir}\"\r\n" +
        $"set \"UPD={updDir}\"\r\n" +
        "echo %DATE% %TIME% start > \"%UPD%\\apply.log\"\r\n" +
        ":wait\r\n" +
        $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul\r\n" +
        "if not errorlevel 1 (timeout /t 1 /nobreak >nul & goto wait)\r\n" +
        "xcopy \"%UPD%\\staging\\*\" \"%APP%\\\" /E /Y /I /Q >> \"%UPD%\\apply.log\" 2>&1\r\n" +
        "if errorlevel 1 goto rollback\r\n" +
        "move /Y \"%UPD%\\pending.txt\" \"%UPD%\\version.txt\" >nul\r\n" +
        "echo ok> \"%UPD%\\result.txt\"\r\n" +
        "start \"\" \"%APP%\\PayrollServer.exe\"\r\n" +
        "exit /b 0\r\n" +
        ":rollback\r\n" +
        "xcopy \"%UPD%\\backup\\*\" \"%APP%\\\" /E /Y /I /Q >> \"%UPD%\\apply.log\" 2>&1\r\n" +
        "echo rollback> \"%UPD%\\result.txt\"\r\n" +
        "start \"\" \"%APP%\\PayrollServer.exe\"\r\n" +
        "exit /b 1\r\n");
    Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"\"{bat}\"\"") { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
    _ = Task.Run(async () => { await Task.Delay(1500); Environment.Exit(0); });
    return Results.Ok(new { restarting = true });
});

// ---------------------------------------------------------------- تحديث العطلات تلقائياً
var holTimer = new Timer(_ => { try { HolidayUpdater.Check(store); } catch { } }, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));
Req(app.MapPost("/api/holidays/update", (int? year, HttpContext c) => store.Write(d =>
{
    var y = year ?? DateTime.Today.Year;
    int n = HolidayUpdater.Apply(d, y);
    store.Audit(Cur(c).Username, "تحديث العطلات", $"{y}: إضافة {n} عطلة");
    return Results.Ok(new { added = n, year = y });
})), "*");

// ---------------------------------------------------------------- نسخ احتياطي يومي تلقائي
var timer = new Timer(_ =>
{
    try
    {
        var today = DateTime.Now.ToString("yyyyMMdd");
        if (!store.Backups().Any(b => b.name.StartsWith("backup-" + today))) store.Backup("auto");
    }
    catch { }
}, null, TimeSpan.FromSeconds(30), TimeSpan.FromHours(1));

// ---------------------------------------------------------------- تشغيل
Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine("=====================================================");
Console.WriteLine("  برنامج الحضور والمرتبات - يعمل الآن");
Console.WriteLine($"  على هذا الجهاز:   http://localhost:{port}");
foreach (var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
    foreach (var ua in ni.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
        Console.WriteLine($"  من الأجهزة الأخرى: http://{ua.Address}:{port}");
Console.WriteLine($"  مجلد البيانات:    {dataDir}");
Console.WriteLine("  لا تغلق هذه النافذة طالما تريد استخدام البرنامج.");
Console.WriteLine("=====================================================");
if (OperatingSystem.IsWindows() && !args.Contains("--no-browser"))
{
    try { Process.Start(new ProcessStartInfo($"http://localhost:{port}") { UseShellExecute = true }); } catch { }
}
app.Run();

// ---------------------------------------------------------------- نماذج الطلبات
public class UserIn { public List<string> Perms { get; set; } public string Branch { get; set; } public string Username { get; set; } public string Name { get; set; } public string Password { get; set; } public string Role { get; set; } public bool? Active { get; set; } }
public class LoginIn { public string Username { get; set; } public string Password { get; set; } }
public class PassIn { public string Old { get; set; } public string New { get; set; } }
public class ClearIn { public string Mode { get; set; } = "month"; public int Month { get; set; } public int Year { get; set; } }
public class TipsCalcIn { public string From { get; set; } public string To { get; set; } public decimal Total { get; set; } public decimal Unit { get; set; } = 1; public List<string> Excluded { get; set; } }
public class TipsRecIn { public List<TipRow> Rows { get; set; } = new(); public decimal Total { get; set; } public decimal Unit { get; set; } = 1; }
public class PaidIn { public string EmpId { get; set; } public bool Paid { get; set; } }
public class SchedRow { public string EmpId { get; set; } public string OffDay { get; set; } public string In { get; set; } public string Out { get; set; } }
public class SchedIn { public string WeekStart { get; set; } public List<SchedRow> Rows { get; set; } = new(); }
public class ChangeIn { public string Title { get; set; } = ""; public string Details { get; set; } = ""; public string Status { get; set; } = ""; public string Note { get; set; } = ""; }
public class VisIn { public string EmpId { get; set; } = ""; public bool Show { get; set; } = true; }
public class ShiftCellIn { public string Date { get; set; } = ""; public string EmpId { get; set; } = ""; public string In { get; set; } = ""; public string Out { get; set; } = ""; public bool Off { get; set; } public bool Reset { get; set; } }
