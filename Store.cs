using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PayrollApp;

public class Store
{
    public AppData Data = new();
    public readonly object Lock = new();
    public readonly string Dir;
    string File_ => Path.Combine(Dir, "data.json");
    string BackupDir => Path.Combine(Dir, "backups");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public Store(string dir)
    {
        Dir = dir;
        Directory.CreateDirectory(Dir);
        Directory.CreateDirectory(BackupDir);
        if (File.Exists(File_))
        {
            Data = JsonSerializer.Deserialize<AppData>(File.ReadAllText(File_), Json) ?? new AppData();
        }
        else
        {
            var seed = Path.Combine(Dir, "seed.json");
            if (!File.Exists(seed)) seed = Path.Combine(AppContext.BaseDirectory, "seed.json");
            if (File.Exists(seed)) { Import(File.ReadAllText(seed), "استيراد أولي"); }
            else Save();
        }
        foreach (var a in Data.Attendance.Where(x => string.IsNullOrEmpty(x.Branch)))
            a.Branch = Data.Employees.FirstOrDefault(e => e.Id == a.EmpId)?.Branch ?? "";
        if (Data.Settings.CompanyName == "اسم الشركة" || string.IsNullOrWhiteSpace(Data.Settings.CompanyName)) { Data.Settings.CompanyName = "سابليكو"; Save(); }
    }

    public void Save()
    {
        lock (Lock)
        {
            var tmp = File_ + ".tmp";
            Data.Version++;
            File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
            if (File.Exists(File_)) File.Replace(tmp, File_, null); else File.Move(tmp, File_);
        }
    }

    public T Read<T>(Func<AppData, T> f) { lock (Lock) return f(Data); }
    public void Write(Action<AppData> f) { lock (Lock) { f(Data); Save(); } }
    public T Write<T>(Func<AppData, T> f) { lock (Lock) { var r = f(Data); Save(); return r; } }

    public void Audit(string user, string action, string details)
    {
        lock (Lock)
        {
            Data.Audit.Add(new AuditEntry { At = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), User = user, Action = action, Details = details });
            if (Data.Audit.Count > 8000) Data.Audit.RemoveRange(0, Data.Audit.Count - 8000);
        }
    }

    public string AttachDir => Path.Combine(Dir, "attachments");

    static void CopyDir(string src, string dst)
    {
        if (!Directory.Exists(src)) return;
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    public string Backup(string reason = "")
    {
        lock (Lock)
        {
            Save();
            var name = $"backup-{DateTime.Now:yyyyMMdd-HHmmss}{(reason == "" ? "" : "-" + reason)}.json";
            File.Copy(File_, Path.Combine(BackupDir, name), true);
            try { if (!string.IsNullOrWhiteSpace(Data.Settings.BackupFolder) && Directory.Exists(Data.Settings.BackupFolder)) { File.Copy(File_, Path.Combine(Data.Settings.BackupFolder, name), true); CopyDir(AttachDir, Path.Combine(Data.Settings.BackupFolder, "attachments")); } } catch { }
            var files = new DirectoryInfo(BackupDir).GetFiles("backup-*.json").OrderByDescending(f => f.CreationTimeUtc).ToList();
            foreach (var f in files.Skip(Math.Max(5, Data.Settings.BackupKeep))) { try { f.Delete(); } catch { } }
            return name;
        }
    }

    public List<(string name, long size, DateTime at)> Backups() =>
        new DirectoryInfo(BackupDir).GetFiles("backup-*.json").OrderByDescending(f => f.CreationTimeUtc)
            .Select(f => (f.Name, f.Length, f.CreationTime)).ToList();

    public string BackupPath(string name) => Path.Combine(BackupDir, Path.GetFileName(name));

    /// استيراد بيانات (موظفين/حضور/عطلات/تبس) من ملف seed
    public int Import(string json, string user)
    {
        var seed = JsonSerializer.Deserialize<AppData>(json, Json) ?? new AppData();
        lock (Lock)
        {
            int n = 0;
            foreach (var e in seed.Employees)
                if (!Data.Employees.Any(x => x.Id == e.Id)) { Data.Employees.Add(e); n++; }
            foreach (var a in seed.Attendance)
            {
                if (Data.Attendance.Any(x => x.EmpId == a.EmpId && x.Date == a.Date)) continue;
                a.LeaveType = LeaveTypes.Normalize(a.LeaveType);
                if (string.IsNullOrEmpty(a.Branch)) a.Branch = Data.Employees.FirstOrDefault(e => e.Id == a.EmpId)?.Branch ?? "";
                if (a.BaseHours <= 0) a.BaseHours = 9;
                Engine.Recalc(a);
                if (a.Key == "") a.Key = Guid.NewGuid().ToString("N");
                a.CreatedBy = string.IsNullOrEmpty(a.CreatedBy) ? "استيراد" : a.CreatedBy;
                Data.Attendance.Add(a); n++;
            }
            foreach (var h in seed.Holidays) if (!Data.Holidays.Any(x => x.Date == h.Date)) Data.Holidays.Add(h);
            foreach (var t in seed.Tips) if (!Data.Tips.Any(x => x.Id == t.Id))
                {
                    Engine.TipsAmounts(t.Rows, t.Total, t.Unit); Data.Tips.Add(t);
                }
            Data.ImportNotes.AddRange(seed.ImportNotes);
            Audit(user, "استيراد بيانات", $"{n} سجل");
            Save();
            return n;
        }
    }
}

public class Session { public string User; public DateTime Expires; }

public static class Auth
{
    public static readonly ConcurrentDictionary<string, Session> Sessions = new();
    static readonly ConcurrentDictionary<string, (int fails, DateTime until)> Fails = new();

    public static (string salt, string hash) Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, salt, 120_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(h));
    }

    public static bool Verify(string password, string salt, string hash)
    {
        var h = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(salt), 120_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(h, Convert.FromBase64String(hash));
    }

    public static bool Locked(string user) => Fails.TryGetValue(user.ToLowerInvariant(), out var f) && f.until > DateTime.UtcNow;
    public static void Fail(string user)
    {
        var k = user.ToLowerInvariant();
        var cur = Fails.GetOrAdd(k, (0, DateTime.MinValue));
        int n = cur.fails + 1;
        Fails[k] = (n, n >= 6 ? DateTime.UtcNow.AddMinutes(5) : DateTime.MinValue);
        if (n >= 6) Fails[k] = (0, DateTime.UtcNow.AddMinutes(5));
    }
    public static void Ok(string user) => Fails.TryRemove(user.ToLowerInvariant(), out _);

    public static string NewSession(string username)
    {
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Sessions[id] = new Session { User = username, Expires = DateTime.UtcNow.AddHours(12) };
        return id;
    }

    public static string Check(string sid)
    {
        if (sid == null || !Sessions.TryGetValue(sid, out var s)) return null;
        if (s.Expires < DateTime.UtcNow) { Sessions.TryRemove(sid, out _); return null; }
        s.Expires = DateTime.UtcNow.AddHours(12);
        return s.User;
    }

    public static readonly Dictionary<string, string[]> Roles = new()
    {
        ["admin"] = new[] { "*" },
        ["accountant"] = new[] { "view", "salary", "attendance.write", "attendance.delete", "employees.write", "payroll", "tips.write", "schedule.write", "eval.write" },
        ["entry"] = new[] { "view", "attendance.write", "employees.write", "changes.request" },
        ["viewer"] = new[] { "view" }
    };

    public static bool CanU(User u, string perm)
    {
        if (u == null) return false;
        if (u.Role == "admin") return true;
        if (u.Perms != null && u.Perms.Count > 0) return u.Perms.Contains(perm);
        return Can(u.Role, perm);
    }

    public static bool Can(string role, string perm) =>
        Roles.TryGetValue(role ?? "", out var p) && (p.Contains("*") || p.Contains(perm));
}
