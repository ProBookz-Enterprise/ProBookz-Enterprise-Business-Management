import { useEffect, useMemo, useState } from "react";
import { api, download } from "../api";
import { t } from "../i18n";
import { FINANCE, MANAGERS, act, daysUntil, fmtDate, go, monthLabel, money, nameIn, num, setQuery, thisMonth, todayStr, toastErr, useApi, useAuth, useLookups, useRoute } from "../lib";
import { Badge, Card, ConfirmButton, D, ErrorBox, Loading, Money, Page, Stat, Table, Tabs, sum } from "../ui";

interface StaffOverview {
  id: string; name: string; designation: string; departmentId: string | null; status: string; joiningDate: string | null; payMethod: string; gross: number;
  leave: { accrued: number; taken: number; planned: number; balance: number; afterPlanned: number };
  gratuity: { years: number; unpaidDays: number; amount: number; eligible: boolean }; advance: number;
  documents: { label: string; date: string; days: number }[]; onLeaveToday: boolean;
}

export function HrPage() {
  const { query } = useRoute();
  const { has, can } = useAuth();
  const tab = query.get("tab") ?? "staff";
  const tabs: [string, string][] = [["staff", "Staff"], ["attendance", "Attendance"], ["leave", "Leave"]];
  if (has("payroll") && can(...FINANCE)) tabs.push(["payroll", "Payroll"]);
  return (
    <Page title="HR & payroll" actions={can(...MANAGERS) && <a className="btn" href="#/lists/staff">Add / edit staff</a>}>
      <Tabs value={tab} onChange={(v) => setQuery({ tab: v })} tabs={tabs} />
      {tab === "staff" && <StaffTab />}
      {tab === "attendance" && <AttendanceTab />}
      {tab === "leave" && <LeaveTab />}
      {tab === "payroll" && <PayrollTab />}
    </Page>
  );
}

function StaffTab() {
  const lk = useLookups();
  const { can } = useAuth();
  const { data, error } = useApi<StaffOverview[]>("/hr/staff-overview");
  const active = (data ?? []).filter((s) => s.status === "active");
  return (
    <>
      {error && <ErrorBox error={error} />}
      <div className="grid">
        <Stat label="Active staff" value={active.length} />
        <Stat label="Monthly salaries" value={money(sum(active, (s) => s.gross))} />
        <Stat label="On leave today" value={active.filter((s) => s.onLeaveToday).length} />
        {can(...FINANCE) && <Stat label="Gratuity liability" value={money(sum(active, (s) => s.gratuity.amount))} tone="amber" />}
      </div>
      <Card>
        <Table rows={data} rowKey={(s) => s.id} cols={[
          { h: "Name", c: (s) => <><b>{s.name}</b>{s.onLeaveToday && <> <Badge text="On leave" tone="blue" /></>}<div className="small muted">{s.designation}{s.departmentId ? " · " + nameIn(lk?.departments, s.departmentId) : ""}</div></> },
          { h: "Joined", c: (s) => <D v={s.joiningDate} /> },
          { h: "Status", c: (s) => <Badge text={s.status} tone={s.status === "active" ? "green" : "grey"} /> },
          ...(can(...FINANCE) ? [{ h: "Gross / month", r: true, c: (s: StaffOverview) => <Money v={s.gross} /> }] : []),
          { h: "Leave balance", r: true, c: (s) => <span title={`Accrued ${s.leave.accrued}, taken ${s.leave.taken}, planned ${s.leave.planned}`}>{s.leave.balance} days</span> },
          ...(can(...FINANCE) ? [
            { h: "Advance due", r: true, c: (s: StaffOverview) => s.advance ? <Money v={s.advance} /> : "" },
            { h: "Gratuity", r: true, c: (s: StaffOverview) => s.gratuity.eligible ? <Money v={s.gratuity.amount} /> : <span className="muted small">under 1 year</span> },
          ] : []),
          { h: "Documents", c: (s) => s.documents.filter((d) => d.days <= 60).map((d) => <div key={d.label}><Badge text={`${d.label} ${d.days < 0 ? "expired" : d.days + "d"}`} tone={d.days < 0 ? "red" : "amber"} /></div>) },
        ]} />
      </Card>
    </>
  );
}

const ATT: [string, string, string][] = [["present", "P", "#1f7a4d"], ["absent", "A", "#b42318"], ["half_day", "H", "#b7791f"], ["late", "L", "#b7791f"], ["leave", "LV", "#1f5fa8"], ["holiday", "HO", "#6b7785"], ["off", "O", "#6b7785"]];
function AttendanceTab() {
  const lk = useLookups();
  const { can } = useAuth();
  const { query } = useRoute();
  const month = query.get("month") ?? thisMonth();
  const { data, reload } = useApi<{ staffId: string; date: string; status: string }[]>(`/hr/attendance?month=${month}`);
  const [pending, setPending] = useState<Record<string, string>>({});
  useEffect(() => setPending({}), [month]);
  const days = new Date(Number(month.slice(0, 4)), Number(month.slice(5, 7)), 0).getDate();
  const map = useMemo(() => { const m: Record<string, string> = {}; for (const a of data ?? []) m[`${a.staffId}|${a.date}`] = a.status; return { ...m, ...pending }; }, [data, pending]);
  if (!lk) return <Loading />;
  const staff = lk.staff.filter((s) => s.status === "active");
  const cycle = (key: string) => {
    if (!can(...MANAGERS)) return;
    const cur = map[key] ?? "";
    const i = ATT.findIndex((x) => x[0] === cur);
    setPending({ ...pending, [key]: i === ATT.length - 1 ? "" : ATT[i + 1][0] });
  };
  const save = async () => {
    const items = Object.entries(pending).map(([k, status]) => { const [staffId, date] = k.split("|"); return { staffId, date, status }; });
    if (await act(() => api.post("/hr/attendance", items), `${items.length} changes saved.`)) { setPending({}); reload(); }
  };
  const markAllPresent = (date: string) => { const p = { ...pending }; for (const s of staff) if (!map[`${s.id}|${date}`]) p[`${s.id}|${date}`] = "present"; setPending(p); };
  return (
    <Card title={monthLabel(month)} actions={<>
      <input type="month" value={month} onChange={(e) => setQuery({ month: e.target.value })} />
      {Object.keys(pending).length > 0 && <button className="btn sm" onClick={save}>Save {Object.keys(pending).length} changes</button>}
    </>}>
      <p className="muted small">Click a cell to change: {ATT.map(([, l, ], i) => <span key={i}>{l} = {ATT[i][0].replace("_", " ")}{i < ATT.length - 1 ? ", " : ""}</span>)}. Absent and half days feed the payroll.</p>
      <div className="table-wrap">
        <table className="att">
          <thead><tr><th>Staff</th>{Array.from({ length: days }, (_, i) => {
            const date = `${month}-${String(i + 1).padStart(2, "0")}`;
            return <th key={i} className="r" title="Mark everyone present" style={{ cursor: "pointer" }} onClick={() => markAllPresent(date)}>{i + 1}</th>;
          })}<th>A</th></tr></thead>
          <tbody>{staff.map((s) => (
            <tr key={s.id}>
              <td>{s.name}</td>
              {Array.from({ length: days }, (_, i) => {
                const key = `${s.id}|${month}-${String(i + 1).padStart(2, "0")}`;
                const st = ATT.find((x) => x[0] === map[key]);
                return <td key={i} onClick={() => cycle(key)} style={{ cursor: "pointer", color: st?.[2], fontWeight: 600, textAlign: "center", background: pending[key] !== undefined ? "#fff8e1" : undefined }}>{st?.[1] ?? "·"}</td>;
              })}
              <td>{Array.from({ length: days }, (_, i) => map[`${s.id}|${month}-${String(i + 1).padStart(2, "0")}`]).reduce((a, x) => a + (x === "absent" ? 1 : x === "half_day" ? 0.5 : 0), 0)}</td>
            </tr>
          ))}</tbody>
        </table>
      </div>
    </Card>
  );
}

interface LeaveRow { id: string; staffId: string; type: string; start: string; end: string; days: number; reason: string; status: string; decisionNote: string }
function LeaveTab() {
  const lk = useLookups();
  const { can, biz } = useAuth();
  const { data, error, reload } = useApi<LeaveRow[]>("/hr/leave");
  const mgr = can(...MANAGERS);
  const [v, setV] = useState({ staffId: biz?.staffId ?? "", type: "annual", start: todayStr(), end: todayStr(), reason: "" });
  if (!lk) return <Loading />;
  const notice = lk.settings.hrLeaveNoticeDays;
  const short = v.type === "annual" && (daysUntil(v.start) ?? 0) < notice;
  return (
    <>
      <Card title="Request leave">
        <form className="form g4" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post("/hr/leave", v), "Leave requested.")) reload(); }}>
          <label>Staff<select required value={v.staffId} disabled={!mgr && !!biz?.staffId} onChange={(e) => setV({ ...v, staffId: e.target.value })}><option value="">Choose…</option>{lk.staff.filter((s) => s.status === "active").map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
          <label>Type<select value={v.type} onChange={(e) => setV({ ...v, type: e.target.value })}>{["annual", "sick", "unpaid", "emergency", "maternity", "parental", "hajj", "compassionate", "other"].map((t) => <option key={t} value={t}>{t}</option>)}</select></label>
          <label>From<input type="date" required value={v.start} onChange={(e) => setV({ ...v, start: e.target.value })} /></label>
          <label>To<input type="date" required value={v.end} onChange={(e) => setV({ ...v, end: e.target.value })} /></label>
          <label className="wide">Reason<input value={v.reason} onChange={(e) => setV({ ...v, reason: e.target.value })} /></label>
          {short && <div className="wide note">Annual leave should be requested {notice} days ahead (company rule). You can still send it.</div>}
          <div className="wide"><button className="btn">Send request</button></div>
        </form>
      </Card>
      <Card title="Leave">
        {error && <ErrorBox error={error} />}
        <Table rows={data} rowKey={(l) => l.id} cols={[
          { h: "Staff", c: (l) => nameIn(lk.staff, l.staffId) }, { h: "Type", c: (l) => l.type }, { h: "From", c: (l) => <D v={l.start} /> }, { h: "To", c: (l) => <D v={l.end} /> },
          { h: "Days", r: true, c: (l) => l.days }, { h: "Reason", c: (l) => l.reason },
          { h: "Status", c: (l) => <Badge text={l.status} tone={l.status === "approved" ? "green" : l.status === "requested" ? "amber" : "grey"} /> },
          { h: "", c: (l) => <span className="row">
            {mgr && l.status === "requested" && <>
              <button className="lnk" onClick={() => act(() => api.post(`/hr/leave/${l.id}/approve`, {}), "Approved.").then(reload)}>Approve</button>
              <button className="lnk red" onClick={() => act(() => api.post(`/hr/leave/${l.id}/reject`, { note: prompt("Reason?") ?? "" }), "Rejected.").then(reload)}>Reject</button>
            </>}
            {(l.status === "requested" || (mgr && l.status === "approved")) && <button className="lnk" onClick={() => act(() => api.post(`/hr/leave/${l.id}/cancel`, {}), "Cancelled.").then(reload)}>Cancel</button>}
          </span> },
        ]} />
      </Card>
    </>
  );
}

function PayrollTab() {
  const { data, error } = useApi<{ id: string; month: string; status: string; approvedAt: string | null }[]>("/payroll");
  const [month, setMonth] = useState(thisMonth());
  return (
    <>
      <Card title="Run payroll">
        <div className="row">
          <input type="month" value={month} onChange={(e) => setMonth(e.target.value)} />
          <button className="btn" onClick={async () => { try { const r = await api.post<{ run: { id: string }; added: number }>(`/payroll/${month}`); go(`/payroll/${r.run.id}`); } catch (e) { toastErr(e); } }}>Create / update payroll</button>
          <span className="muted small">Adds every staff member working that month, with absences from attendance, unpaid leave and advance recovery.</span>
        </div>
      </Card>
      <Card title="Payroll runs">
        {error && <ErrorBox error={error} />}
        <Table rows={data} onRow={(r) => go(`/payroll/${r.id}`)} cols={[
          { h: "Month", c: (r) => <b>{monthLabel(r.month)}</b> },
          { h: "Status", c: (r) => <Badge text={r.status === "approved" ? "Approved" : "Draft"} tone={r.status === "approved" ? "green" : "amber"} /> },
          { h: "Approved", c: (r) => r.approvedAt ? fmtDate(r.approvedAt) : "" },
        ]} />
      </Card>
    </>
  );
}

interface PayLine {
  id: string; staffId: string; basic: number; housing: number; transport: number; food: number; otherAllowance: number; absentDays: number; unpaidLeaveDays: number;
  overtimeHours: number; bonus: number; otherAddition: number; commissionAmount: number; advanceRecovery: number; fines: number; otherDeduction: number;
  payMethod: string; absenceDeduction: number; overtimeAmount: number; net: number; roundingAdjust: number;
}
export function PayrollRunPage({ id }: { id: string }) {
  const lk = useLookups();
  const { can } = useAuth();
  const { data, error, reload } = useApi<{ run: { id: string; month: string; status: string }; lines: { line: PayLine; staff: string; gross: number; paid: number }[]; total: number }>(`/payroll/${id}`);
  const [edit, setEdit] = useState<PayLine | null>(null);
  const [from, setFrom] = useState("");
  const [slip, setSlip] = useState<string | null>(null);
  if (error) return <Page title="Payroll"><ErrorBox error={error} /></Page>;
  if (!data || !lk) return <Page title="Payroll"><Loading /></Page>;
  const draft = data.run.status === "draft";
  const owner = can("owner", "cfo");
  const banks = lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);
  const slipLine = data.lines.find((l) => l.line.id === slip);
  return (
    <Page title={`Payroll ${monthLabel(data.run.month)}`} actions={<>
      <Badge text={draft ? "Draft" : "Approved"} tone={draft ? "amber" : "green"} />
      {draft && owner && <button className="btn" onClick={() => confirm("Approve this payroll? Lines can't be edited after.") && act(() => api.post(`/payroll/${id}/approve`), "Approved.").then(reload)}>Approve</button>}
      {draft && <button className="btn2" onClick={() => act(() => api.post(`/payroll/${data.run.month}`), "Updated.").then(reload)}>Add missing staff</button>}
      {!draft && owner && <button className="btn2" onClick={() => act(() => api.post(`/payroll/${id}/unapprove`), "Back to draft.").then(reload)}>Back to draft</button>}
      {!draft && <button className="btn2" onClick={() => download(`/payroll/${id}/sif`).catch(toastErr)}>WPS SIF file</button>}
      <button className="btn2" onClick={() => window.print()}>Print</button>
      {draft && owner && <ConfirmButton label="Delete" className="btn2" confirm="Delete this payroll?" onClick={() => act(() => api.del(`/payroll/${id}`), "Deleted.").then(() => go("/hr?tab=payroll"))} />}
    </>}>
      {edit && <PayLineEditor line={edit} onDone={() => { setEdit(null); reload(); }} />}
      <Card>
        <Table rows={data.lines} rowKey={(l) => l.line.id} onRow={draft ? (l) => setEdit(l.line) : undefined} cols={[
          { h: "Staff", c: (l) => <b>{l.staff}</b> },
          { h: "Gross", r: true, c: (l) => <Money v={l.gross} />, total: (rs) => sum(rs, (x) => x.gross) },
          { h: "Absent", r: true, c: (l) => l.line.absentDays + l.line.unpaidLeaveDays || "" },
          { h: "Absence ded.", r: true, c: (l) => l.line.absenceDeduction ? <Money v={-l.line.absenceDeduction} /> : "" },
          { h: "Overtime", r: true, c: (l) => l.line.overtimeAmount ? <Money v={l.line.overtimeAmount} /> : "" },
          { h: "Additions", r: true, c: (l) => { const a = l.line.bonus + l.line.otherAddition + l.line.commissionAmount; return a ? <Money v={a} /> : ""; } },
          { h: "Deductions", r: true, c: (l) => { const d = l.line.advanceRecovery + l.line.fines + l.line.otherDeduction; return d ? <Money v={-d} /> : ""; } },
          { h: "Net", r: true, c: (l) => <b><Money v={l.line.net} /></b>, total: (rs) => sum(rs, (x) => x.line.net) },
          { h: "Paid by", c: (l) => l.line.payMethod.toUpperCase() },
          { h: "Paid", r: true, c: (l) => l.paid >= l.line.net - 0.005 && l.line.net > 0 ? <Badge text="Paid" tone="green" /> : l.paid ? <Money v={l.paid} /> : "" },
          { h: "", c: (l) => <span className="row" onClick={(e) => e.stopPropagation()}>
            <button className="lnk" onClick={() => setSlip(l.line.id)}>Payslip</button>
            {!draft && l.paid < l.line.net - 0.005 && <button className="lnk" disabled={!from} title={from ? "" : "Choose 'Pay from' below"} onClick={() => act(() => api.post(`/payroll/lines/${l.line.id}/pay`, { from }), `Salary paid to ${l.staff}.`).then(reload)}>Pay</button>}
          </span> },
        ]} />
        {!draft && <div className="row noprint" style={{ marginTop: 10 }}>
          <select aria-label={t("ui.payFrom")} value={from} onChange={(e) => setFrom(e.target.value)}><option value="">Pay from…</option>{banks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
          <button className="btn sm" disabled={!from} onClick={() => act(async () => { const r = await api.post<{ paid: number }>(`/payroll/${id}/pay-all`, { from }); alert(`${r.paid} salaries paid.`); }).then(reload)}>Pay all unpaid</button>
          <span className="muted small">Each salary is saved as an expense (advance recovery reduces the staff advance).</span>
        </div>}
      </Card>
      {slipLine && <Card title={`Payslip — ${slipLine.staff}`} actions={<button className="lnk" onClick={() => setSlip(null)}>Close</button>}>
        <div className="doc" style={{ maxWidth: 520 }}>
          <div className="doc-head"><div><b>{lk.settings.businessName}</b></div><div style={{ textAlign: "right" }}><div className="doc-title">Payslip</div>{monthLabel(data.run.month)}</div></div>
          <p><b>{slipLine.staff}</b></p>
          <table className="totals" style={{ width: "100%" }}><tbody>
            {([["Basic", slipLine.line.basic], ["Housing", slipLine.line.housing], ["Transport", slipLine.line.transport], ["Food", slipLine.line.food], ["Other allowance", slipLine.line.otherAllowance], ["Overtime", slipLine.line.overtimeAmount], ["Bonus", slipLine.line.bonus], ["Commission", slipLine.line.commissionAmount], ["Other addition", slipLine.line.otherAddition]] as [string, number][]).filter(([, v]) => v).map(([k, v]) => <tr key={k}><td>{k}</td><td className="r"><Money v={v} /></td></tr>)}
            {([["Absence / unpaid leave", slipLine.line.absenceDeduction], ["Advance recovery", slipLine.line.advanceRecovery], ["Fines", slipLine.line.fines], ["Other deduction", slipLine.line.otherDeduction]] as [string, number][]).filter(([, v]) => v).map(([k, v]) => <tr key={k}><td>Less: {k}</td><td className="r">−<Money v={v} /></td></tr>)}
            {slipLine.line.roundingAdjust !== 0 && <tr><td>Rounding</td><td className="r"><Money v={slipLine.line.roundingAdjust} /></td></tr>}
            <tr className="grand"><td>Net pay</td><td className="r"><Money v={slipLine.line.net} /></td></tr>
          </tbody></table>
          <p style={{ marginTop: 30 }}>Received: ____________________</p>
        </div>
      </Card>}
    </Page>
  );
}

function PayLineEditor({ line, onDone }: { line: PayLine; onDone: () => void }) {
  const [v, setV] = useState(line);
  const f = (k: keyof PayLine, l: string) => <label>{l}<input type="number" step="0.01" min="0" value={v[k] as number} onChange={(e) => setV({ ...v, [k]: num(e.target.value) })} /></label>;
  return (
    <Card title="Edit payroll line">
      <form className="form g4" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.put(`/payroll/lines/${line.id}`, v), "Saved.")) onDone(); }}>
        {f("absentDays", "Absent days")}{f("unpaidLeaveDays", "Unpaid leave days")}{f("overtimeHours", "Overtime hours")}{f("bonus", "Bonus")}
        {f("commissionAmount", "Commission")}{f("otherAddition", "Other addition")}{f("advanceRecovery", "Advance recovery")}{f("fines", "Fines")}{f("otherDeduction", "Other deduction")}
        <label>Paid by<select value={v.payMethod} onChange={(e) => setV({ ...v, payMethod: e.target.value })}><option value="cash">Cash</option><option value="bank">Bank</option><option value="wps">WPS</option></select></label>
        <div className="wide row"><button className="btn">Save & recalculate</button><button type="button" className="btn2" onClick={onDone}>Cancel</button></div>
      </form>
    </Card>
  );
}
