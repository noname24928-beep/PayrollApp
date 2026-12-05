/* طبقة الأوفلاين والمزامنة: الموبايل يحفظ نسخة كاملة، ويسجل محلياً، ويرسل التغييرات للكمبيوتر لما يتوصل */
const Off = (() => {
  const EN = (typeof PayEngine !== 'undefined') ? PayEngine : require('./engine.js');
  const KIND = EN.KIND, LT = EN.LT;
  const SERVER_ONLY = [/^\/api\/users/, /^\/api\/audit/, /^\/api\/backup/, /^\/api\/import/, /^\/api\/password/, /^\/api\/export\//, /^\/api\/holidays\/update/, /^\/api\/attendance\/[^\/]+\/files/, /^\/api\/changes/, /^\/api\/update/];

  // ---------------------------------------------------------------- تخزين
  const KV = (() => {
    const mem = {};
    if (typeof indexedDB === 'undefined') return {
      get: async k => mem[k], set: async (k, v) => { mem[k] = v; }
    };
    let dbp = null;
    const open = () => dbp || (dbp = new Promise((res, rej) => {
      const r = indexedDB.open('payroll-offline', 1);
      r.onupgradeneeded = () => r.result.createObjectStore('kv');
      r.onsuccess = () => res(r.result); r.onerror = () => rej(r.error);
    }));
    return {
      get: async k => { const db = await open(); return new Promise((res, rej) => { const q = db.transaction('kv').objectStore('kv').get(k); q.onsuccess = () => res(q.result); q.onerror = () => rej(q.error); }); },
      set: async (k, v) => { const db = await open(); return new Promise((res, rej) => { const tx = db.transaction('kv', 'readwrite'); tx.objectStore('kv').put(v, k); tx.oncomplete = () => res(); tx.onerror = () => rej(tx.error); }); }
    };
  })();

  let S = { snap: null, outbox: [], conflicts: [], auth: null, offlineSession: false, lastSync: null, idMap: {} };
  let online = false, needLogin = false, syncing = false;
  const listeners = [];
  const status = () => ({ online, needLogin, pending: S.outbox.length, conflicts: S.conflicts.length, lastSync: S.lastSync, hasData: !!S.snap });
  function notify() { listeners.forEach(f => { try { f(status()); } catch (e) { } }); }
  async function persist() { await KV.set('state', S); notify(); }
  async function load() { const v = await KV.get('state'); if (v) S = Object.assign(S, v); notify(); }

  function setOnline(v) { online = v; notify(); }
  const uid = () => 'tmp-' + Date.now().toString(36) + Math.random().toString(36).slice(2, 8);
  const err = (msg, status = 400) => Object.assign(new Error(msg), { status });
  const num = v => (v === null || v === undefined || v === '') ? 0 : Number(v);

  // ---------------------------------------------------------------- الشبكة
  async function net(method, url, body, opts = {}) {
    const init = { method, credentials: 'same-origin', headers: {} };
    if (Off.cookie) init.headers.Cookie = Off.cookie;
    if (body !== undefined && body !== null && method !== 'GET') { init.headers['Content-Type'] = 'application/json'; init.body = JSON.stringify(body); }
    const r = await fetch(url, init);
    if (opts.blob) { if (!r.ok) throw err('تعذر التصدير', r.status); return r.blob(); }
    let j = null; try { j = await r.json(); } catch (e) { }
    if (!r.ok) throw err((j && j.error) || ('خطأ ' + r.status), r.status);
    return j;
  }

  // ---------------------------------------------------------------- كلمة السر على الموبايل (للدخول بدون نت)
  async function pbkdf2(pw, saltBytes) {
    const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(pw), 'PBKDF2', false, ['deriveBits']);
    const bits = await crypto.subtle.deriveBits({ name: 'PBKDF2', salt: saltBytes, iterations: 120000, hash: 'SHA-256' }, key, 256);
    return new Uint8Array(bits);
  }
  const b64 = u8 => btoa(String.fromCharCode(...u8));
  const unb64 = s => Uint8Array.from(atob(s), c => c.charCodeAt(0));
  async function saveVerifier(username, pw) {
    const salt = crypto.getRandomValues(new Uint8Array(16));
    const h = await pbkdf2(pw, salt);
    S.auth = Object.assign(S.auth || {}, { username, salt: b64(salt), hash: b64(h) });
  }
  async function checkVerifier(username, pw) {
    if (!S.auth || !S.auth.salt || S.auth.username.toLowerCase() !== username.trim().toLowerCase()) return false;
    const h = await pbkdf2(pw, unb64(S.auth.salt));
    return b64(h) === S.auth.hash;
  }

  // ---------------------------------------------------------------- حالة محلية مساعدة
  const emp = (d, id) => (d.employees || []).find(e => e.id === id);
  const locked = (d, date) => !!(d.settings.lockedUntil) && date <= d.settings.lockedUntil;
  function addDays(s, n) { const d = EN.D(s); d.setUTCDate(d.getUTCDate() + n); return EN.S(d); }

  function normAtt(a) {
    a.leaveType = EN.normalizeLeave(a.leaveType);
    a.in = EN.hm(EN.parseMin(a.in)); a.out = EN.hm(EN.parseMin(a.out));
    a.notes = (a.notes || '').trim();
    if (a.nextDay && a.in !== '' && a.out !== '' && !a.notes.includes('انصراف ثاني يوم')) {
      a.notes = (a.notes === '' ? '' : a.notes + ' - ') + `[انصراف ثاني يوم: ${addDays(a.date, 1)}]`;
    }
    if (!a.nextDay) a.notes = a.notes.replace(/\s*-?\s*\[انصراف ثاني يوم[^\]]*\]/g, '').trim();
    EN.recalc(a);
  }
  function applyLeave(d, a) {
    a.deducted = '';
    const e = emp(d, a.empId); if (!e) return '';
    const c = EN.classify(a); if (c.k !== KIND.Leave) return '';
    if (c.cat === LT.Annual) { if (num(e.annualLeave) > 0) { e.annualLeave -= 1; a.deducted = 'annual'; } else return 'تنبيه: رصيد الإجازات السنوية للموظف صفر'; }
    else if (c.cat === LT.Comp) { if (num(e.compBalance) > 0) { e.compBalance -= 1; a.deducted = 'comp'; } else return 'تنبيه: رصيد الإجازات البديلة للموظف صفر'; }
    return '';
  }
  function revertLeave(d, a) {
    const e = emp(d, a.empId);
    if (e) { if (a.deducted === 'annual') e.annualLeave = num(e.annualLeave) + 1; else if (a.deducted === 'comp') e.compBalance = num(e.compBalance) + 1; }
    a.deducted = '';
  }
  function checkAtt(d, date, baseHours, inT, outT) {
    if (!EN.D(date)) return 'التاريخ غير صحيح';
    if (!(baseHours > 0 && baseHours <= 24)) return 'ساعات العمل الأساسية غير صحيحة';
    if (inT && EN.parseMin(inT) === null) return 'وقت الحضور غير صحيح';
    if (outT && EN.parseMin(outT) === null) return 'وقت الانصراف غير صحيح';
    if (locked(d, date)) return `هذه الفترة مقفلة (حتى ${d.settings.lockedUntil}). اطلب من المدير فتحها.`;
    return '';
  }
  function queue(method, url, body, extra = {}) {
    S.outbox.push(Object.assign({ id: uid(), at: new Date().toISOString(), method, url, body }, extra));
  }
  function dropTmp(key) { S.outbox = S.outbox.filter(o => !(o.tmpKey === key || o.tmpId === key || (o.url || '').includes(key))); }

  // ---------------------------------------------------------------- الكتابة المحلية (بنفس قواعد السيرفر)
  const W = {
    attendance_create(d, body) {
      const e = emp(d, (body.empId || '').trim());
      if (!e) throw err('اختر موظفاً صحيحاً');
      const m = checkAtt(d, body.date, num(body.baseHours), body.in, body.out); if (m) throw err(m);
      if (d.attendance.some(x => x.empId === e.id && x.date === body.date)) throw err(`هذا الموظف مسجل بالفعل في ${body.date} ولا يمكن تكراره. استخدم تعديل الحضور.`, 409);
      const a = Object.assign({}, body, { key: uid(), empId: e.id, empName: e.name, job: e.job, holiday: body.holiday || '', deducted: '', branch: body.branch || e.branch || '' });
      if (!a.holiday) { const h = EN.holidayName(d, a.date); if (h.found) a.holiday = h.name; }
      normAtt(a);
      const warn = applyLeave(d, a);
      a.createdBy = S.auth && S.auth.username; a.createdAt = new Date().toISOString().slice(0, 16).replace('T', ' ');
      d.attendance.push(a);
      queue('POST', '/api/attendance', Object.assign({}, body), { tmpKey: a.key });
      return { record: a, warning: warn, balance: { annualLeave: e.annualLeave, compBalance: e.compBalance } };
    },
    attendance_update(d, key, n) {
      const a = d.attendance.find(x => x.key === key); if (!a) throw err('السجل غير موجود', 404);
      if (locked(d, a.date)) throw err(`هذه الفترة مقفلة (حتى ${d.settings.lockedUntil}).`, 403);
      revertLeave(d, a);
      const date = n.date || a.date;
      const m = checkAtt(d, date, num(n.baseHours), n.in, n.out); if (m) { applyLeave(d, a); throw err(m); }
      if (d.attendance.some(x => x.key !== key && x.empId === a.empId && x.date === date)) { applyLeave(d, a); throw err('يوجد سجل آخر لنفس الموظف في هذا التاريخ', 409); }
      if (n.branch) a.branch = n.branch;
      Object.assign(a, { date, baseHours: n.baseHours, in: n.in, out: n.out, leaveType: n.leaveType, notes: n.notes, absPerm: !!n.absPerm, absUnperm: !!n.absUnperm, nextDay: !!n.nextDay, holiday: n.holiday || a.holiday });
      normAtt(a);
      const warn = applyLeave(d, a);
      queue('PUT', '/api/attendance/' + key, n);
      return { record: a, warning: warn };
    },
    attendance_delete(d, key) {
      const a = d.attendance.find(x => x.key === key); if (!a) throw err('السجل غير موجود', 404);
      if (locked(d, a.date)) throw err(`هذه الفترة مقفلة (حتى ${d.settings.lockedUntil}).`, 403);
      revertLeave(d, a);
      d.attendance = d.attendance.filter(x => x.key !== key);
      if (key.startsWith('tmp-')) dropTmp(key); else queue('DELETE', '/api/attendance/' + key, null);
      return {};
    },
    employee_create(d, body) {
      const id = String(body.id || '').trim();
      if (!id || !(body.name || '').trim()) throw err('كود الموظف واسمه مطلوبان');
      const ex = emp(d, id); if (ex) throw err(`هذا الكود مسجل مسبقاً باسم: ${ex.name}`, 409);
      const e = W.empFill({ id, incomplete: false }, body);
      d.employees.push(e);
      queue('POST', '/api/employees', body);
      return e;
    },
    employee_update(d, id, body) {
      const ex = emp(d, id); if (!ex) throw err('الموظف غير موجود', 404);
      if (!(body.name || '').trim()) throw err('الاسم مطلوب');
      const oldName = ex.name;
      W.empFill(ex, body);
      if (oldName !== ex.name) d.attendance.filter(a => a.empId === id).forEach(a => a.empName = ex.name);
      d.attendance.filter(a => a.empId === id).forEach(a => a.job = ex.job);
      queue('PUT', '/api/employees/' + encodeURIComponent(id), body);
      return ex;
    },
    empFill(dst, src) {
      const o = Object.assign({}, dst);
      Object.assign(dst, {
        id: dst.id, name: (src.name || '').trim(), phone: String(src.phone || '').trim(), branch: (src.branch || '').trim(),
        dept: (src.dept || '').trim(), job: (src.job || '').trim(), hireDate: EN.D(src.hireDate) ? src.hireDate : '',
        annualLeave: num(src.annualLeave), compBalance: num(src.compBalance), carryBalance: num(src.carryBalance),
        female: !!src.female, shiftIn: src.shiftIn || '', shiftOut: src.shiftOut || '', weeklyOff: src.weeklyOff || '',
        active: src.active !== false, notes: src.notes || '', incomplete: false
      });
      if (S.snap.canSalary) { dst.basicSalary = Math.max(0, num(src.basicSalary)); dst.allowances = Math.max(0, num(src.allowances)); }
      else { dst.basicSalary = o.basicSalary || 0; dst.allowances = o.allowances || 0; }
      return dst;
    },
    decision(d, dc) {
      const e = emp(d, dc.empId); if (!e) throw err('الموظف غير موجود', 404);
      if (!EN.D(dc.from) || !EN.D(dc.to)) throw err('الفترة غير صحيحة');
      const old = d.decisions.find(x => x.empId === dc.empId && x.from === dc.from && x.to === dc.to);
      d.decisions = d.decisions.filter(x => x !== old);
      const nd = Object.assign({ basicOverride: -1, allowOverride: -1, extraAdd: 0, extraDeduct: 0, note: '', holidayChoices: {}, unusedChoice: '' }, dc,
        { savedBy: S.auth && S.auth.username, savedAt: new Date().toISOString().slice(0, 16).replace('T', ' ') });
      d.decisions.push(nd);
      const p = EN.payroll(d, e, dc.from, dc.to);
      nd.appliedComp = p.holidayLeaveDays; nd.appliedCarry = p.unusedCarry;
      e.compBalance = num(e.compBalance) + nd.appliedComp - num(old && old.appliedComp);
      e.carryBalance = num(e.carryBalance) + nd.appliedCarry - num(old && old.appliedCarry);
      queue('PUT', '/api/payroll/decision', dc);
      return { payroll: p, balances: { compBalance: e.compBalance, carryBalance: e.carryBalance, annualLeave: e.annualLeave } };
    },
    tips_create(d, t) {
      if (!EN.D(t.from) || !EN.D(t.to)) throw err('حدد الفترة');
      if (!(num(t.total) > 0)) throw err('اكتب مبلغ التبس');
      const rows = (t.rows || []).map(r => Object.assign({}, r));
      EN.tipsAmounts(rows, num(t.total), num(t.unit) || 1);
      const rec = { id: uid(), from: t.from, to: t.to, total: num(t.total), unit: num(t.unit) || 1, rows, createdBy: S.auth && S.auth.username, createdAt: new Date().toISOString().slice(0, 16).replace('T', ' ') };
      d.tips.push(rec);
      queue('POST', '/api/tips', Object.assign({}, t, { rows }), { tmpId: rec.id });
      return rec;
    },
    evaluation_create(d, e) {
      const em = emp(d, e.empId); if (!em) throw err('اختر الموظف');
      if (!Array.isArray(e.scores) || e.scores.length !== 14 || e.scores.some(s => s < 0 || s > 5)) throw err('الدرجات من 0 إلى 5 لكل البنود الـ14');
      const total = e.scores.reduce((a, b) => a + b, 0), percent = total / 70;
      const rec = { id: uid(), empId: e.empId, name: em.name, job: em.job, date: EN.D(e.date) ? e.date : new Date().toISOString().slice(0, 10), evaluator: e.evaluator || '', scores: e.scores, notes: e.notes || [], comment: e.comment || '', total, percent, grade: EN.grade(percent) };
      d.evals.push(rec);
      queue('POST', '/api/evals', e, { tmpId: rec.id });
      return rec;
    }
  };

  // جدول الشيفتات (نسخة مطابقة لـEngine.BuildSchedule على السيرفر)
  function buildGrid(d, startStr) {
    const st = d.settings;
    const start = EN.D(startStr);
    const days = [0,1,2,3,4,5,6].map(i => new Date(start.getTime() + i * 86400000));
    const emps = (d.employees || []).filter(e => e.active !== false && e.inSchedule !== false)
      .sort((a, b) => (EN.jobRank(a.job) - EN.jobRank(b.job)) || EN.idCmp(a.id, b.id));
    const shifts = d.shifts || [];
    return emps.map(e => ({
      id: e.id, name: e.name, job: e.job,
      cells: days.map(dt => {
        const date = EN.S(dt), name = EN.dayName(date);
        const inT = e.shiftIn ? e.shiftIn : st.defaultShiftIn;
        const outT = e.shiftOut ? e.shiftOut : (e.female ? st.womenShiftOut : st.defaultShiftOut);
        let off = !!e.weeklyOff && EN.norm(name) === EN.norm(e.weeklyOff);
        const c = { date, name, off, in: inT, out: outT, over: false };
        const ov = shifts.find(x => x.empId === e.id && x.date === date);
        if (ov) {
          c.over = true; c.off = !!ov.off;
          if (!ov.off) { c.in = ov.in ? ov.in : inT; c.out = ov.out ? ov.out : outT; }
        }
        return c;
      })
    }));
  }

  // ---------------------------------------------------------------- القراءة المحلية
  function local(method, url, body) {
    const u = new URL(url, 'http://x'), path = u.pathname, p = Object.fromEntries(u.searchParams);
    const d = S.snap;
    if (d && !d.shifts) d.shifts = [];
    if (!d) throw err('لا توجد بيانات محلية بعد. افتح البرنامج وأنت متصل بالكمبيوتر مرة واحدة على الأقل.', 503);
    const sortDesc = (a, b) => a.date < b.date ? 1 : a.date > b.date ? -1 : (a.empId < b.empId ? -1 : 1);
    if (method === 'GET') {
      if (path === '/api/bootstrap') {
        const user = S.auth && S.auth.user;
        if (!user) throw err('سجّل الدخول أولاً', 401);
        const today = new Date().toISOString().slice(0, 10);
        return { user, settings: d.settings, holidays: d.holidays.slice().sort((a, b) => a.date < b.date ? -1 : 1), leaveTypes: EN.LT_ALL, importNotes: [], cycle: EN.cycle(d.settings, today), today, offline: true };
      }
      if (path === '/api/employees') return d.employees.slice().sort((a, b) => EN.idCmp(a.id, b.id));
      if (path.startsWith('/api/employee-info/')) {
        const id = decodeURIComponent(path.split('/').pop()); const e = emp(d, id); if (!e) return null;
        const last = d.attendance.filter(a => a.empId === id).map(a => a.date).sort().pop() || '';
        return { id: e.id, name: e.name, job: e.job, annualLeave: e.annualLeave, compBalance: e.compBalance, carryBalance: e.carryBalance, lastDate: last };
      }
      if (path === '/api/attendance') {
        const list = EN.filterAtt(d, p.emp || '', p.from || '', p.to || '').sort(sortDesc);
        return list.slice(0, Number(p.limit) || 1000);
      }
      if (path === '/api/holiday') { const h = EN.holidayName(d, p.date || ''); return { name: h.name }; }
      if (path === '/api/report/summary') return { rows: EN.summary(d, p.emp || '', p.from, p.to), from: p.from, to: p.to };
      if (path === '/api/report/payroll') {
        if (!EN.D(p.from) || !EN.D(p.to)) throw err('حدد بداية ونهاية الفترة');
        const ids = [...new Set(EN.filterAtt(d, p.emp || '', p.from, p.to).map(a => a.empId))].sort(EN.idCmp);
        const rows = ids.map(id => EN.payroll(d, emp(d, id) || { id, name: id, basicSalary: 0, allowances: 0 }, p.from, p.to));
        return { rows, from: p.from, to: p.to };
      }
      if (path === '/api/report/detail') {
        const ids = [...new Set(EN.filterAtt(d, p.emp || '', p.from, p.to).map(a => a.empId))].sort(EN.idCmp);
        const list = ids.map(id => {
          const e = emp(d, id) || { id, name: id, job: '' };
          const pr = EN.payroll(d, e, p.from || '0000-01-01', p.to || '9999-12-31');
          return { emp: { id: e.id, name: e.name, job: e.job }, daysAttended: pr.daysAttended, otMin: pr.otMin, delayMin: pr.delayMin, weekly: pr.weekly, annual: pr.annual, sick: pr.sick, casual: pr.casual, public: pr.public, comp: pr.comp, permAbs: pr.permAbs, unpermAbs: pr.unpermAbs, rows: pr.rows };
        });
        return { list, from: p.from, to: p.to };
      }
      if (path === '/api/tips') return d.tips.slice().sort((a, b) => a.to < b.to ? 1 : -1);
      if (path === '/api/evals') return d.evals.slice().sort((a, b) => a.date < b.date ? 1 : -1);
      if (path.startsWith('/api/leave/')) {
        const id = decodeURIComponent(path.split('/').pop()); const e = emp(d, id);
        if (!e) throw err('الموظف غير موجود', 404);
        const mv = [];
        (d.attendance || []).filter(a => a.empId === id && a.deducted).forEach(a => mv.push({ date: a.date,
          type: a.deducted === 'annual' ? 'خصم من رصيد الإجازات السنوية' : 'خصم من رصيد الإجازات البديلة', delta: -1, note: a.notes || '' }));
        (d.decisions || []).filter(x => x.empId === id).forEach(x => {
          if (x.appliedComp > 0) mv.push({ date: x.to, type: 'إضافة إجازة بديلة (عن عطلة رسمية)', delta: x.appliedComp, note: x.note || '' });
          if (x.appliedCarry > 0) mv.push({ date: x.to, type: 'ترحيل إجازات أسبوعية', delta: x.appliedCarry, note: x.note || '' });
        });
        mv.sort((a, b) => a.date < b.date ? 1 : a.date > b.date ? -1 : 0);
        return { id: e.id, name: e.name, annual: e.annualLeave, comp: e.compBalance, carry: e.carryBalance, movements: mv };
      }
      if (path === '/api/users' || path === '/api/audit' || path === '/api/backups') throw err('هذه الصفحة تحتاج اتصال بالكمبيوتر', 503);
      if (path === '/api/status') return { setupNeeded: false, company: d.settings.companyName, version: '1.0', offline: true };
    }
    if (method === 'POST') {
      if (path === '/api/tips/calc') {
        if (!EN.D(body.from) || !EN.D(body.to)) throw err('حدد الفترة');
        const rows = EN.tipsDays(d, body.from, body.to);
        rows.forEach(r => r.excluded = (body.excluded || []).includes(r.empId));
        EN.tipsAmounts(rows, num(body.total), num(body.unit) || 1);
        return { rows };
      }
      if (path === '/api/tips/recompute') { const rows = (body.rows || []).map(r => Object.assign({}, r)); EN.tipsAmounts(rows, num(body.total), num(body.unit) || 1); return { rows }; }
      if (path === '/api/attendance') {
        const r = W.attendance_create(d, body); return r;
      }
      if (path === '/api/employees') return W.employee_create(d, body);
      if (path === '/api/tips') return W.tips_create(d, body);
      if (path === '/api/evals') return W.evaluation_create(d, body);
      if (path === '/api/schedule/defaults') {
        for (const r of body || []) { const e = emp(d, r.empId); if (!e) continue; e.weeklyOff = r.offDay || ''; e.shiftIn = r.in || ''; e.shiftOut = r.out || ''; }
        queue('POST', '/api/schedule/defaults', body); return {};
      }
      if (path === '/api/schedule') {
        if (!EN.D(body.weekStart)) throw err('حدد تاريخ بداية الأسبوع');
        const start = EN.D(body.weekStart);
        const days = [0,1,2,3,4,5,6].map(i => { const dt = new Date(start.getTime() + i * 86400000); const sd = EN.S(dt); return { date: sd, name: EN.dayName(sd) }; });
        const rows = buildGrid(d, body.weekStart).map(r => ({ id: r.id, name: r.name, job: r.job,
          cells: r.cells.map(c => ({ date: c.date, off: c.off, in: c.in, out: c.out, over: c.over })) }));
        return { days, rows };
      }
      if (path === '/api/payroll/decision') return W.decision(d, body);
    }
    if (method === 'PUT') {
      if (path.startsWith('/api/attendance/')) return W.attendance_update(d, decodeURIComponent(path.split('/').pop()), body);
      if (path.startsWith('/api/employees/')) return W.employee_update(d, decodeURIComponent(path.split('/').pop()), body);
      if (path === '/api/payroll/decision') return W.decision(d, body);
      if (path === '/api/schedule/visibility') {
        const e = emp(d, body.empId); if (!e) throw err('الموظف غير موجود', 404);
        e.inSchedule = !!body.show; queue('PUT', '/api/schedule/visibility', body);
        return { id: e.id, inSchedule: e.inSchedule };
      }
      if (path === '/api/schedule/cell') {
        if (!EN.D(body.date)) throw err('التاريخ غير صحيح');
        if (!emp(d, body.empId)) throw err('الموظف غير موجود', 404);
        d.shifts = (d.shifts || []).filter(x => !(x.empId === body.empId && x.date === body.date));
        if (!body.reset) {
          const inT = (body.in || '').trim(), outT = (body.out || '').trim();
          if (!body.off && inT && EN.parseMin(inT) === null) throw err('وقت الحضور غير صحيح');
          if (!body.off && outT && EN.parseMin(outT) === null) throw err('وقت الانصراف غير صحيح');
          d.shifts.push({ date: body.date, empId: body.empId, off: !!body.off, in: EN.hm(EN.parseMin(inT)), out: EN.hm(EN.parseMin(outT)) });
        }
        queue('PUT', '/api/schedule/cell', body);
        return {};
      }
      if (path === '/api/settings') {
        d.settings = Object.assign({}, d.settings, body); queue('PUT', '/api/settings', body); return d.settings;
      }
      if (path === '/api/holidays') {
        const clean = (body || []).filter(h => EN.D(h.date) && (h.name || '').trim()).map(h => ({ date: h.date, name: h.name.trim() }));
        d.holidays = clean; queue('PUT', '/api/holidays', body); return clean;
      }
      if (path.startsWith('/api/tips/') && path.endsWith('/paid')) {
        const id = path.split('/')[3]; const t = d.tips.find(x => x.id === id); const r = t && t.rows.find(x => x.empId === body.empId);
        if (!r) throw err('غير موجود', 404);
        r.paid = !!body.paid; queue('PUT', path, body, { tmpId: id.startsWith('tmp-') ? id : undefined }); return t;
      }
    }
    if (method === 'DELETE') {
      if (path.startsWith('/api/attendance/')) return W.attendance_delete(d, decodeURIComponent(path.split('/').pop()));
      if (path.startsWith('/api/employees/')) {
        const id = decodeURIComponent(path.split('/').pop());
        const force = u.searchParams.get('force') === 'true';
        const e = emp(d, id); if (!e) throw err('الموظف غير موجود', 404);
        const recs = d.attendance.filter(a => a.empId === id).length;
        if (recs > 0 && !force) throw err(`للموظف ${recs} سجل حضور. اختاري الحذف الكامل (مع سجلاته) أو عطّليه بدل الحذف.`, 409);
        d.attendance = d.attendance.filter(a => a.empId !== id);
        d.decisions = d.decisions.filter(x => x.empId !== id);
        d.shifts = (d.shifts || []).filter(x => x.empId !== id);
        d.employees = d.employees.filter(x => x.id !== id);
        queue('DELETE', '/api/employees/' + encodeURIComponent(id) + (force ? '?force=true' : ''), null);
        return { deleted: recs };
      }
      if (path.startsWith('/api/tips/')) {
        const id = path.split('/').pop(); d.tips = d.tips.filter(t => t.id !== id);
        if (id.startsWith('tmp-')) dropTmp(id); else queue('DELETE', path, null); return {};
      }
      if (path.startsWith('/api/evals/')) {
        const id = path.split('/').pop(); d.evals = d.evals.filter(e => e.id !== id);
        if (id.startsWith('tmp-')) dropTmp(id); else queue('DELETE', path, null); return {};
      }
    }
    throw err('هذه العملية غير متاحة أوفلاين', 404);
  }

  // ---------------------------------------------------------------- المزامنة
  function remap(s) {
    let out = s;
    for (const [tmp, real] of Object.entries(S.idMap)) out = out.split(tmp).join(real);
    return out;
  }
  async function pushOutbox() {
    while (S.outbox.length) {
      const op = S.outbox[0];
      if (op.method === 'UPLOAD' || op.method === 'UPLOAD_THUMB') {
        const isThumb = op.method === 'UPLOAD_THUMB', kvKey = (isThumb ? 'thumb:' : 'file:') + op.fileId;
        const url = remap(op.url);
        const bytes = await KV.get(kvKey);
        if (!bytes) { S.outbox.shift(); continue; }
        try {
          const init = { method: 'POST', body: new Blob([bytes], { type: op.mime }), credentials: 'same-origin', headers: { 'Content-Type': op.mime } };
          if (Off.cookie) init.headers.Cookie = Off.cookie;
          const r = await fetch(url, init);
          if (r.status === 401) { needLogin = true; notify(); return false; }
          if (r.status >= 500) return false;
          if (!r.ok) { const j = await r.json().catch(() => ({})); S.conflicts.push({ at: new Date().toISOString(), op: { method: 'UPLOAD', url, body: null }, message: j.error || 'تعذر رفع المرفق' }); }
        } catch (e) { setOnline(false); return false; }
        await KV.set(kvKey, undefined);
        S.outbox.shift();
        continue;
      }
      const url = remap(op.url);
      const body = op.body == null ? undefined : JSON.parse(remap(JSON.stringify(op.body)));
      let res;
      try {
        res = await net(op.method, url, body);
      } catch (e) {
        if (e.status === 401) { needLogin = true; notify(); return false; }
        if (e.status && e.status >= 500) return false;
        if (!e.status) { setOnline(false); return false; }
        // تعارض حضور: نعيد المحاولة كمزامنة (المدير يطبّق التعديل على السجل الموجود)
        if (e.status === 409 && op.method === 'POST' && /^\/api\/attendance/.test(url) && !url.includes('sync=')) {
          S.outbox[0] = Object.assign({}, op, { url: url + (url.includes('?') ? '&' : '?') + 'sync=true' });
          continue;
        }
        // سجل اتشال من السيرفر أصلاً: التعديل/الحذف مالوش لازمة
        if (e.status === 404 && (op.method === 'PUT' || op.method === 'DELETE') && /^\/api\/attendance/.test(url)) { S.outbox.shift(); continue; }
        // رفض السيرفر العملية (تعارض أو خطأ في البيانات): نسجلها كتعارض ونكمل
        S.conflicts.push({ at: new Date().toISOString(), op: { method: op.method, url, body }, message: e.message });
        S.outbox.shift(); continue;
      }
      if (op.tmpKey && res && res.record && res.record.key) S.idMap[op.tmpKey] = res.record.key;
      if (op.tmpId && res && res.id) S.idMap[op.tmpId] = res.id;
      S.outbox.shift();
    }
    S.idMap = {};
    return true;
  }
  let syncRunning = null, syncAgain = false;
  async function syncNow() {
    if (!S.offlineSession) return;
    if (syncRunning) { syncAgain = true; return syncRunning; }
    syncRunning = (async () => {
      do {
        syncAgain = false;
        await runSync();
      } while (syncAgain);
    })().finally(() => { syncRunning = null; });
    return syncRunning;
  }
  async function runSync() {
    let v;
    try { v = await net('GET', '/api/sync/version'); }
    catch (e) { if (e.status === 401) { needLogin = true; notify(); } else setOnline(false); return; }
    setOnline(true); needLogin = false;
    if (S.outbox.length) { const ok = await pushOutbox(); if (!ok) { await persist(); return; } }
    if (!S.snap || S.snap.version !== v.version) S.snap = await net('GET', '/api/sync/snapshot');
    S.lastSync = new Date().toISOString();
    await persist();
  }

  // ---------------------------------------------------------------- الواجهة اللي بتناديها الصفحة
  async function api(method, url, body, opts = {}) {
    const path = new URL(url, 'http://x').pathname;
    if (method === 'DELETE' && /^\/api\/attendance\/[^\/]+\/files\/pend-/.test(path)) {
      const parts = path.split('/');
      return removePending(decodeURIComponent(parts[3]), parts[5]);
    }
    if (opts.blob || SERVER_ONLY.some(rx => rx.test(path))) {
      try { return await net(method, url, body, opts); }
      catch (e) { if (!e.status) { setOnline(false); throw err('هذه الصفحة تحتاج اتصال بالكمبيوتر'); } throw e; }
    }
    if (path === '/api/status') {
      try { const r = await net('GET', url); setOnline(true); return r; }
      catch (e) { setOnline(false); return { setupNeeded: false, company: (S.snap && S.snap.settings.companyName) || 'برنامج الحضور والمرتبات', offline: true }; }
    }
    if (path === '/api/setup' || path === '/api/login') {
      let r;
      try { r = await net('POST', url, body); }
      catch (e) {
        if (e.status) throw e;                    // خطأ حقيقي من السيرفر (كلمة سر غلط مثلاً)
        setOnline(false);
        if (path === '/api/login' && await checkVerifier(body.username, body.password)) {
          S.offlineSession = true; await persist(); return { ok: true, offline: true };
        }
        throw err('لا يوجد اتصال، والدخول بدون نت يحتاج تكون دخلت مرة وأنت متصل', 401);
      }
      setOnline(true);
      await saveVerifier(body.username, body.password);
      S.offlineSession = true; S.auth.username = body.username;
      await persist();
      try { await syncNow(); } catch (e) { }
      return r;
    }
    if (path === '/api/logout') {
      try { await net('POST', url); } catch (e) { }
      S.offlineSession = false; await persist(); return {};
    }
    if (path === '/api/bootstrap') {
      if (!S.offlineSession) throw err('سجّل الدخول أولاً', 401);
      if (!S.auth || !S.auth.user || online) {
        try {
          const r = await net('GET', url);
          setOnline(true); needLogin = false;
          S.auth = Object.assign(S.auth || {}, { user: r.user, username: r.user.username });
          await persist(); await syncNow();
          return r;
        } catch (e) { if (e.status && e.status !== 401) throw e; setOnline(false); }
      }
      return local('GET', url);
    }
    // كل الباقي: من النسخة المحلية (بيتسجل ويتعرض حتى من غير نت)
    if (!S.offlineSession) throw err('سجّل الدخول أولاً', 401);
    const r = local(method, url, body);
    await persist();
    if (method !== 'GET' && online) syncNow();
    return r;
  }

  // مرفق من الموبايل: بيتحفظ جوه الموبايل ويترفع أول ما يتصل
  // صورة مصغّرة للصور (بتتعمل في المتصفح وبتتبعت مع الملف)
  async function makeThumb(file) {
    if (!file || !/^image\//.test(file.type || '')) return null;
    try {
      const img = await createImageBitmap(file);
      const k = Math.min(1, 320 / Math.max(img.width, img.height));
      const c = (typeof OffscreenCanvas !== 'undefined') ? new OffscreenCanvas(Math.max(1, Math.round(img.width * k)), Math.max(1, Math.round(img.height * k)))
        : Object.assign(document.createElement('canvas'), { width: Math.max(1, Math.round(img.width * k)), height: Math.max(1, Math.round(img.height * k)) });
      c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
      if (c.convertToBlob) return await c.convertToBlob({ type: 'image/jpeg', quality: 0.8 });
      return await new Promise(res => c.toBlob(res, 'image/jpeg', 0.8));
    } catch (e) { return null; }
  }
  async function queueUpload(key, file) {
    const id = 'f' + Date.now().toString(36) + Math.random().toString(36).slice(2, 10);
    const bytes = await file.arrayBuffer();
    await KV.set('file:' + id, bytes);
    const mime = file.type || 'application/octet-stream';
    S.outbox.push({ id: uid(), at: new Date().toISOString(), method: 'UPLOAD',
      url: `/api/attendance/${encodeURIComponent(key)}/files?name=${encodeURIComponent(file.name)}&id=${id}`, fileId: id, mime });
    const th = await makeThumb(file);
    if (th) {
      await KV.set('thumb:' + id, await th.arrayBuffer());
      S.outbox.push({ id: uid(), at: new Date().toISOString(), method: 'UPLOAD_THUMB',
        url: `/api/attendance/${encodeURIComponent(key)}/files/${id}/thumb`, fileId: id, mime: 'image/jpeg' });
    }
    const rec = (S.snap && S.snap.attendance || []).find(a => a.key === key);
    if (rec) { rec.files = rec.files || []; rec.files.push({ id: 'pend-' + id, name: file.name, size: file.size, mime, pending: true, fileId: id }); }
    await persist();
    return { pending: true, name: file.name };
  }
  // حذف مرفق لسه متبعتش: بيتشال من الموبايل ومن قايمة الرفع
  async function removePending(key, pid) {
    const rec = (S.snap && S.snap.attendance || []).find(a => a.key === key);
    const f = rec && (rec.files || []).find(x => x.id === pid);
    if (f) {
      rec.files = rec.files.filter(x => x !== f);
      S.outbox = S.outbox.filter(o => o.fileId !== f.fileId);
      await KV.set('file:' + f.fileId, undefined);
      await KV.set('thumb:' + f.fileId, undefined);
    }
    await persist();
    return {};
  }

  // التغييرات اللي اترفضت: عرضها وتجاهلها
  function getConflicts() { return S.conflicts.slice(); }
  async function discardConflict(i) { S.conflicts.splice(i, 1); await persist(); }
  async function discardAllConflicts() { S.conflicts = []; await persist(); }

  // إعادة محاولة التعارضات بتاعة الحضور كمزامنة
  function retryConflicts() {
    const keep = [];
    for (const c of S.conflicts) {
      const u = c.op.url || '';
      if (!String(c.op.method).startsWith('UPLOAD') && /^\/api\/attendance/.test(u)) {
        const url = u.includes('sync=') ? u : u + (u.includes('?') ? '&' : '?') + 'sync=true';
        S.outbox.push({ id: uid(), at: new Date().toISOString(), method: c.op.method, url, body: c.op.body });
      } else keep.push(c);
    }
    S.conflicts = keep;
    return persist().then(() => syncNow());
  }

  function start() {
    setInterval(() => { if (S.offlineSession) syncNow(); }, 30 * 60 * 1000);
    window.addEventListener('online', () => syncNow());
    syncNow();
  }
  return { api, load, start, syncNow, retryConflicts, getConflicts, discardConflict, discardAllConflicts, queueUpload, makeThumb, onStatus: f => { listeners.push(f); f(status()); }, status, cookie: null, _S: () => S, _setS: x => { S = x; } };
})();
if (typeof module !== 'undefined' && module.exports) module.exports = Off;
else window.Off = Off;
