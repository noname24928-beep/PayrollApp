/* محرك الحسابات - نسخة JavaScript مطابقة لـEngine.cs (تشتغل على الموبايل من غير السيرفر) */
(function (root) {
  const DAY_NAMES = ['الأحد','الإثنين','الثلاثاء','الأربعاء','الخميس','الجمعة','السبت'];
  const LT = {
    Weekly: 'إجازة أسبوعية', Annual: 'من رصيد الإجازات', Sick: 'إجازة مرضي',
    Casual: 'إجازة عارضة', Public: 'عطلة رسمية', Comp: 'إجازة بديلة'
  };
  const LT_ALL = [LT.Weekly, LT.Annual, LT.Sick, LT.Casual, LT.Public, LT.Comp];
  const KIND = { None: 0, Attended: 1, Leave: 2, PermAbs: 3, UnpermAbs: 4 };

  const num = v => (v === null || v === undefined || v === '') ? 0 : Number(v);
  const pad2 = n => String(n).padStart(2, '0');
  // تقريب مثل Math.Round(x, n, AwayFromZero)
  function r2(v) { const s = v < 0 ? -1 : 1; return s * Math.round((Math.abs(v) + 1e-9) * 100) / 100; }
  // تقريب بنك (ToEven) مثل Math.Round الافتراضي في C#
  function roundEven(x) { const f = Math.floor(x); const d = x - f; if (d > 0.5) return f + 1; if (d < 0.5) return f; return (f % 2 === 0) ? f : f + 1; }
  function roundAway(x) { return x < 0 ? -Math.round(-x) : Math.round(x); }

  function parseMin(t) {
    if (t === null || t === undefined) return null;
    t = String(t).trim(); if (!t) return null;
    t = t.replace(/صباحاً|صباحا/g, 'AM').replace(/مساءً|مساء/g, 'PM');
    const up = t.toUpperCase();
    const pm = up.endsWith('PM'), am = up.endsWith('AM');
    t = t.replace(/AM|PM|am|pm/g, '').trim();
    const p = t.split(':');
    if (!/^\d+$/.test(p[0].trim())) return null;
    let h = parseInt(p[0], 10), m = 0;
    if (p.length > 1) { if (!/^\d+$/.test(p[1].trim())) return null; m = parseInt(p[1], 10); }
    if (h < 0 || h > 23 || m < 0 || m > 59) return null;
    if (pm && h < 12) h += 12;
    if (am && h === 12) h = 0;
    return h * 60 + m;
  }
  function hm(m) { if (m === null || m === undefined) return ''; return pad2(Math.floor(m / 60)) + ':' + pad2(m % 60); }

  function normalizeLeave(t) {
    t = (t || '').trim();
    if (t === '' || t === 'بدون إجازة' || t === '-' || t === '0' || t === 'لا يوجد') return '';
    if (t.startsWith('H ') || t.includes('Public') || t.includes('Holiday') || t.includes('رسمية')) return LT.Public;
    if (t.includes('مرض')) return LT.Sick;
    if (t.includes('عارضة')) return LT.Casual;
    if (t.includes('أسبوعية') || t.includes('اسبوعية')) return LT.Weekly;
    if (t.includes('بديلة') || t.includes('بديل') || t.includes('تعويض')) return LT.Comp;
    if (t.includes('رصيد') || t.includes('سنوية')) return LT.Annual;
    return t;
  }

  function recalc(a) {
    a.actualMin = 0; a.otMin = 0; a.delayMin = 0;
    const i = parseMin(a.in), o = parseMin(a.out);
    if (i === null || o === null) return a;
    let diff = o - i;
    if (a.nextDay || diff < 0) diff += 1440;
    a.actualMin = diff;
    const base = roundAway(num(a.baseHours) * 60);
    if (diff > base) a.otMin = diff - base;
    else if (diff > 0 && diff < base) a.delayMin = base - diff;
    return a;
  }

  function roundMin(m, mode) {
    if (mode === 'nearest15') return Math.floor((m + 7) / 15) * 15;
    if (mode === 'up15') return Math.floor((m + 14) / 15) * 15;
    if (mode === 'down15') return Math.floor(m / 15) * 15;
    return m;
  }

  function classify(a) {
    if (a.absUnperm) return { k: KIND.UnpermAbs, cat: '' };
    if (a.absPerm) return { k: KIND.PermAbs, cat: '' };
    if (num(a.actualMin) > 0 || (a.in || '') !== '' || (a.out || '') !== '') return { k: KIND.Attended, cat: '' };
    const lt = normalizeLeave(a.leaveType);
    if (lt !== '') return { k: KIND.Leave, cat: lt };
    return { k: KIND.None, cat: '' };
  }

  function D(s) { if (!s || !/^\d{4}-\d{2}-\d{2}$/.test(s)) return null; const [y, m, d] = s.split('-').map(Number); return new Date(Date.UTC(y, m - 1, d)); }
  function S(dt) { return dt.getUTCFullYear() + '-' + pad2(dt.getUTCMonth() + 1) + '-' + pad2(dt.getUTCDate()); }
  function dayName(s) { const d = D(s); return d ? DAY_NAMES[d.getUTCDay()] : ''; }
  function dayNumber(s) { const d = D(s); return d ? Math.floor(d.getTime() / 86400000) : null; }

  function cycle(settings, dayStr) {
    const sd = Math.min(28, Math.max(1, num(settings.payrollStartDay) || 21));
    const d = D(dayStr) || new Date();
    const y = d.getUTCFullYear(), m = d.getUTCMonth(), dd = d.getUTCDate();
    const start = dd >= sd ? new Date(Date.UTC(y, m, sd)) : new Date(Date.UTC(y, m - 1, sd));
    const end = new Date(Date.UTC(start.getUTCFullYear(), start.getUTCMonth() + 1, start.getUTCDate() - 1));
    return [S(start), S(end)];
  }

  function holidayName(data, date) {
    const h = (data.holidays || []).find(x => x.date === date);
    return h ? { found: true, name: h.name || '' } : { found: false, name: '' };
  }

  function matchEmp(q, id, name) {
    q = (q || '').trim();
    if (!q) return true;
    return id === q || (name || '').toLowerCase().includes(q.toLowerCase());
  }
  function filterAtt(data, q, from, to) {
    return (data.attendance || []).filter(a => matchEmp(q, a.empId, a.empName)
      && (!from || a.date >= from) && (!to || a.date <= to));
  }
  function idCmp(a, b) {
    const na = /^-?\d+$/.test(a) ? parseInt(a, 10) : 9999, nb = /^-?\d+$/.test(b) ? parseInt(b, 10) : 9999;
    if (na !== nb) return na - nb;
    return a < b ? -1 : a > b ? 1 : 0;
  }

  function summary(data, q, from, to) {
    const res = {};
    const st = data.settings;
    const list = filterAtt(data, q, from, to).slice().sort((x, y) => x.date < y.date ? -1 : x.date > y.date ? 1 : 0);
    for (const a of list) {
      if (!res[a.empId]) res[a.empId] = { empId: a.empId, name: a.empName, job: a.job, daysAttended: 0, officialMin: 0, actualMin: 0, otMin: 0, delayMin: 0, netOtMin: 0, weekly: 0, annual: 0, sick: 0, casual: 0, public: 0, comp: 0, permAbs: 0, unpermAbs: 0, fileNames: [] };
      const r = res[a.empId];
      const c = classify(a);
      r.fileNames.push(...(a.files || []).map(f => f.name));
      if (c.k === KIND.Attended) {
        r.daysAttended++;
        r.officialMin += roundAway(num(a.baseHours) * 60);
        r.actualMin += num(a.actualMin);
      } else if (c.k === KIND.Leave) {
        if (c.cat === LT.Weekly) r.weekly++;
        else if (c.cat === LT.Sick) r.sick++;
        else if (c.cat === LT.Casual) r.casual++;
        else if (c.cat === LT.Public) r.public++;
        else if (c.cat === LT.Comp) r.comp++;
        else r.annual++;
      } else if (c.k === KIND.PermAbs) r.permAbs++;
      else if (c.k === KIND.UnpermAbs) r.unpermAbs++;
      if (c.k === KIND.Attended) {
        r.otMin += roundMin(num(a.otMin), st.otRounding);
        r.delayMin += roundMin(num(a.delayMin), st.delayRounding);
      }
    }
    const rows = Object.values(res);
    for (const r of rows) r.netOtMin = Math.max(0, r.otMin - r.delayMin);
    return rows.sort((x, y) => idCmp(x.empId, y.empId));
  }

  function findEmp(data, id) { return (data.employees || []).find(e => e.id === id); }
  function findDecision(data, id, from, to) { return (data.decisions || []).find(x => x.empId === id && x.from === from && x.to === to); }

  function payroll(data, emp, from, to) {
    const s = data.settings;
    const dec = findDecision(data, emp.id, from, to);
    const p = {
      empId: emp.id, name: emp.name, job: emp.job, from, to,
      basic: 0, allowances: 0, daily: 0, hourly: 0, daysAttended: 0, otMin: 0, delayMin: 0,
      weekly: 0, annual: 0, sick: 0, casual: 0, public: 0, comp: 0, permAbs: 0, unpermAbs: 0,
      holidayWorked: [], weeklyEntitlement: 0, weeklyUsed: 0, unusedDays: 0, unusedChoice: '',
      otPay: 0, delayDed: 0, absDed: 0, holidayPay: 0, holidayLeaveDays: 0, unusedCash: 0, unusedCarry: 0,
      extraAdd: 0, extraDeduct: 0, note: '', net: 0, salaryMissing: false, rows: []
    };
    p.basic = (dec && typeof dec.basicOverride === 'number' && dec.basicOverride >= 0) ? dec.basicOverride : num(emp.basicSalary);
    p.allowances = (dec && typeof dec.allowOverride === 'number' && dec.allowOverride >= 0) ? dec.allowOverride : num(emp.allowances);
    p.salaryMissing = p.basic <= 0;
    p.daily = p.basic / num(s.daysInMonth || 30);
    p.hourly = p.daily / num(s.payHoursPerDay || 9);
    const perMin = p.hourly / 60 * num(s.otMultiplier || 1);
    const perMinDelay = p.hourly / 60;

    const list = (data.attendance || []).filter(x => x.empId === emp.id && x.date >= from && x.date <= to)
      .sort((x, y) => x.date < y.date ? -1 : x.date > y.date ? 1 : 0);
    for (const a of list) {
      const c = classify(a);
      const dn = dayName(a.date);
      const row = {
        fileNames: (a.files || []).map(f => f.name), nextDay: !!a.nextDay,
        date: a.date, dayName: dn, status: '', in: a.in || '', out: a.out || '', holiday: a.holiday || '', leaveType: a.leaveType || '',
        baseMin: roundAway(num(a.baseHours) * 60), actualMin: num(a.actualMin), otRaw: 0, ot: 0, delay: 0,
        otPay: 0, delayDed: 0, absDed: 0, permAbs: c.k === KIND.PermAbs, unpermAbs: c.k === KIND.UnpermAbs, notes: a.notes || ''
      };
      if (c.k === KIND.Attended) {
        p.daysAttended++;
        row.status = 'حضور';
        row.otRaw = num(a.otMin);
        row.ot = roundMin(num(a.otMin), s.otRounding);
        row.delay = roundMin(num(a.delayMin), s.delayRounding);
        row.otPay = r2(row.ot * perMin);
        row.delayDed = r2(row.delay * perMinDelay);
        p.otMin += row.ot; p.delayMin += row.delay;
        const hn = holidayName(data, a.date);
        const isHol = hn.found || (a.holiday && !a.holiday.includes('رمضان'));
        if (isHol) {
          let name = hn.name; if (name === '') name = a.holiday || '';
          row.status = 'حضور في عطلة رسمية';
          let ch = dec && dec.holidayChoices && dec.holidayChoices[a.date] ? dec.holidayChoices[a.date] : s.defaultHolidayChoice;
          p.holidayWorked.push({ date: a.date, name, choice: ch });
        }
      } else if (c.k === KIND.Leave) {
        row.status = c.cat;
        if (c.cat === LT.Weekly) p.weekly++;
        else if (c.cat === LT.Sick) p.sick++;
        else if (c.cat === LT.Casual) p.casual++;
        else if (c.cat === LT.Public) p.public++;
        else if (c.cat === LT.Comp) p.comp++;
        else p.annual++;
      } else if (c.k === KIND.PermAbs) {
        p.permAbs++; row.status = 'غياب بإذن'; row.absDed = r2(p.daily * num(s.absPermDays));
      } else if (c.k === KIND.UnpermAbs) {
        p.unpermAbs++; row.status = 'غياب بدون إذن'; row.absDed = r2(p.daily * num(s.absUnpermDays));
      } else row.status = '—';
      p.rows.push(row);
    }
    p.otPay = r2(p.rows.reduce((t, x) => t + x.otPay, 0));
    p.delayDed = r2(p.rows.reduce((t, x) => t + x.delayDed, 0));
    p.absDed = r2(p.rows.reduce((t, x) => t + x.absDed, 0));

    let hp = 0;
    for (const h of p.holidayWorked) {
      if (h.choice === 'paid1') hp += p.daily;
      else if (h.choice === 'paid2') hp += p.daily * 2;
      else if (h.choice === 'leave') p.holidayLeaveDays++;
    }
    p.holidayPay = r2(hp);

    const f = dayNumber(from), t = dayNumber(to);
    const days = (f !== null && t !== null) ? Math.max(1, t - f + 1) : num(s.daysInMonth);
    p.weeklyEntitlement = roundAway(num(s.weeklyOffPerPeriod) * days / num(s.daysInMonth || 30));
    p.weeklyUsed = p.weekly;
    p.unusedDays = p.daysAttended > 0 ? Math.max(0, p.weeklyEntitlement - p.weeklyUsed) : 0;
    p.unusedChoice = dec && dec.unusedChoice ? dec.unusedChoice : s.defaultUnusedChoice;
    if (p.unusedChoice === 'cash') p.unusedCash = r2(p.unusedDays * p.daily);
    else if (p.unusedChoice === 'carry') p.unusedCarry = p.unusedDays;

    p.extraAdd = dec ? num(dec.extraAdd) : 0;
    p.extraDeduct = dec ? num(dec.extraDeduct) : 0;
    p.note = dec ? (dec.note || '') : '';
    p.net = r2(p.basic + p.allowances + p.otPay + p.holidayPay + p.unusedCash + p.extraAdd - p.delayDed - p.absDed - p.extraDeduct);
    return p;
  }

  function tipsDays(data, from, to) {
    const days = {}, names = {};
    for (const a of filterAtt(data, '', from, to)) {
      if (classify(a).k !== KIND.Attended) continue;
      if (!days[a.empId]) days[a.empId] = new Set();
      days[a.empId].add(a.date);
      const e = findEmp(data, a.empId);
      names[a.empId] = e ? e.name : a.empName;
    }
    return Object.keys(days).map(id => ({ empId: id, name: names[id], days: days[id].size, excluded: false, paid: false, share: 0, amount: 0 }))
      .sort((x, y) => idCmp(x.empId, y.empId));
  }

  function tipsAmounts(rows, total, unit) {
    if (!(unit > 0)) unit = 0.01;
    const sumDays = rows.filter(r => !r.excluded).reduce((t, r) => t + r.days, 0);
    for (const r of rows) { r.share = 0; r.amount = 0; }
    if (sumDays <= 0 || total <= 0) return rows;
    const units = roundEven(total / unit);
    const act = rows.filter(r => !r.excluded && r.days > 0);
    const calc = act.map(r => ({ r, exact: r.days / sumDays * units }));
    for (const c of calc) { c.r.share = c.r.days / sumDays; c.r.amount = Math.floor(c.exact) * unit; }
    let used = calc.reduce((t, c) => t + Math.floor(c.exact), 0);
    let left = units - used;
    const order = calc.slice().sort((a, b) => {
      const fa = a.exact - Math.floor(a.exact), fb = b.exact - Math.floor(b.exact);
      if (fb !== fa) return fb - fa;
      return b.r.days - a.r.days;
    });
    for (const c of order) { if (left <= 0) break; c.r.amount += unit; left--; }
    for (const r of rows) r.amount = Math.round(r.amount * 1e6) / 1e6;
    return rows;
  }

  const DEFAULT_JOBS = ['مدير فرع','مدير تشغيل','مسئول فرع','شيفات','مساعدين شيفات','التصنيع','الكاشير','سائقين','الاستيور'];
  function jobRank(j) {
    j = j || '';
    if (j.includes('مدير')) return 1;
    if (j.includes('مسئول')) return 2;
    if (j.includes('شيفات') && !j.includes('مساعد')) return 3;
    if (j.includes('مساعد')) return 4;
    if (j.includes('كاشير')) return 5;
    if (j.includes('تصنيع')) return 6;
    if (j.includes('سائق')) return 7;
    if (j.includes('استيور')) return 8;
    return 9;
  }
  function norm(t) { t = (t || '').trim().replace(/أ|إ|آ/g, 'ا'); return t.startsWith('ال') ? t.substring(2) : t; }
  function grade(pct) { return pct >= 0.9 ? 'ممتاز' : pct >= 0.8 ? 'جيد جداً' : pct >= 0.65 ? 'جيد' : 'بحاجة لتطوير'; }

  const api = {
    DAY_NAMES, LT, LT_ALL, KIND, parseMin, hm, normalizeLeave, recalc, roundMin, classify,
    D, S, dayName, cycle, summary, payroll, tipsDays, tipsAmounts, jobRank, norm, grade, filterAtt, idCmp, holidayName, r2
  };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  root.PayEngine = api;
})(typeof window !== 'undefined' ? window : globalThis);
