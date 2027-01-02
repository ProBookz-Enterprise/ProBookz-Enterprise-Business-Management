/* Data pool: every entry with filters, pages of 100, corrections, and decisions on exactly the rows that were chosen. */
import { useEffect, useState } from "react";
import { api, download, qs } from "../api";
import { ask, saveWithCredit } from "../ask";
import { t } from "../i18n";
import type { Key } from "../locales/en";
import { FINANCE, MANAGERS, act, fmtDT, live, money, nameIn, num, r2, setQuery, toastErr, toastOk, todayStr, useApi, useAuth, useLookups, useRoute, type Lookups } from "../lib";
import { APPROVERS } from "../nav";
import { Badge, Card, ClearFilters, D, ErrorBox, Money, Page, RangeFilter, Table, useRange } from "../ui";
import { RuleNote, useRuleAnswer } from "./Rules";
import { differs, ruled, useEmployees, type RecordRow } from "./Sales";

type Step = "manager" | "final" | "reject" | "reopen";
interface PageOf { page: number; pages: number; size: number; total: number; rejected: number; totals: { amount: number; serviceCharge: number; custTotal: number; profit: number | null }; rows: RecordRow[] }
interface Choice { version: number; total: number; status: string; no: string }
const monthsAgo = (n: number) => { const [y, m, d] = todayStr().split("-").map(Number); const last = new Date(Date.UTC(y, m - n, 0)).getUTCDate(); return new Date(Date.UTC(y, m - 1 - n, Math.min(d, last))).toISOString().slice(0, 10); };
const ALL = { from: "0001-01-01", to: "9999-12-31" };
const fits = (step: Step, status: string) => step === "manager" ? status === "pending" : step === "final" ? status === "manager_approved" : step === "reopen" ? status === "manager_approved" || status === "cfo_approved" : status !== "rejected";

export function DataPool() {
  const lk = useLookups();
  const { can } = useAuth();
  const { query } = useRoute();
  const everything = query.get("period") === "all";
  const range = useRange();
  const { from, to } = everything ? ALL : range;
  const f = { customer: query.get("customer"), agent: query.get("agent"), staff: query.get("staff"), cashBook: query.get("cashBook"), status: query.get("status"), kind: query.get("kind"), q: query.get("q"), batch: query.get("batch") };
  const filter = { from, to, ...f };
  const { data, error, loading, reload } = useApi<PageOf>(`/records/page${qs({ ...filter, page: query.get("page") })}`);
  const [edit, setEdit] = useState<RecordRow | null>(null);
  const [history, setHistory] = useState<RecordRow | null>(null);
  /** chosen entries with the version that was on the screen; they stay chosen on other pages */
  const [chosen, setChosen] = useState<Map<string, Choice>>(new Map());
  const [busy, setBusy] = useState(false);
  const mgr = can(...MANAGERS), approver = can(...APPROVERS), approvals = !!lk?.settings.approvals;
  const key = JSON.stringify(filter);
  useEffect(() => { setChosen(new Map()); }, [key]); // other filters: a new choice, so nothing is decided that is not on the list
  // the same rule as the server: the final approval locks the entry
  const mayChange = (r: RecordRow) => !approvals || (r.status === "cfo_approved" ? false : r.status !== "manager_approved" || mgr);
  const mayReject = (r: RecordRow) => mgr && r.status !== "rejected" && (!approvals || r.status !== "cfo_approved" || approver);
  const change = (p: Record<string, string | null>) => setQuery({ ...p, page: null });
  const sel = (k: "customer" | "agent" | "staff" | "cashBook", text: string, list: { id: string; name: string }[] | undefined) => (
    <select aria-label={text} value={f[k] ?? ""} onChange={(e) => change({ [k]: e.target.value })}><option value="">{text}</option>{(list ?? []).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select>
  );
  const pick = (r: RecordRow, on: boolean) => setChosen((c) => { const n = new Map(c); if (on) n.set(r.id, { version: r.rowVersion, total: r.custTotal, status: r.status, no: r.txnNo }); else n.delete(r.id); return n; });
  const rows = data?.rows;
  const pageChosen = !!rows?.length && rows.every((r) => chosen.has(r.id));

  /** Says how many entries and how much money, then sends exactly these with their versions. */
  const decide = async (step: Step, set: Map<string, Choice>, scope: string) => {
    const list = [...set].filter(([, c]) => fits(step, c.status));
    if (!list.length) { toastErr(new Error(t("pool.noneFit"))); return; }
    const total = list.reduce((a, [, c]) => a + (c.status === "rejected" ? 0 : c.total), 0);
    const reason = await ask({
      title: t(`pool.${step}Title` as Key, { n: list.length }), ok: t(`pool.${step}` as Key), reason: step === "reject" || step === "reopen" ? t("set.reason") : undefined,
      text: <><p>{scope} {t("pool.scope", { n: list.length, total: money(total) })}{set.size > list.length && <> {t("pool.notFit", { n: set.size - list.length })}</>}</p><p className="small muted">{list.slice(0, 12).map(([, c]) => c.no).join(", ")}{list.length > 12 ? " …" : ""}</p></>,
    });
    if (reason === null) return;
    setBusy(true);
    if (await act(() => api.post("/records/review", { step, reason, rows: list.map(([id, c]) => ({ id, version: c.version })) }), t(`pool.${step}Done` as Key, { n: list.length }))) setChosen(new Map());
    setBusy(false); void reload();
  };
  const everyone = async (step: Step) => {
    try {
      const s = await api.get<{ total: number; rows: { id: string; rowVersion: number; txnNo: string; status: string; custTotal: number }[] }>(`/records/review-set${qs({ ...filter, step })}`);
      if (s.total > s.rows.length) { toastErr(new Error(t("pool.tooMany", { n: s.total, max: s.rows.length }))); return; }
      await decide(step, new Map(s.rows.map((r) => [r.id, { version: r.rowVersion, total: r.custTotal, status: r.status, no: r.txnNo }])), t("pool.allFound"));
    } catch (e) { toastErr(e); }
  };
  const one = (r: RecordRow, step: Step) => decide(step, new Map([[r.id, { version: r.rowVersion, total: r.custTotal, status: r.status, no: r.txnNo }]]), "");
  const approve = (r: RecordRow) => act(() => api.post(`/records/${r.id}/approve`, { version: r.rowVersion }), t("pool.approvedOne", { no: r.txnNo })).then(reload);
  const { role } = useAuth();
  const restore = async (r: RecordRow) => { if (await saveWithCredit(role, (creditReason) => api.post<object>(`/records/${r.id}/restore`, { version: r.rowVersion, creditReason }))) toastOk(t("pool.restored")); void reload(); };
  const remove = async (r: RecordRow) => {
    const reason = await ask({ title: t("pool.deleteTitle", { no: r.txnNo }), text: t("pool.deleteText"), reason: t("set.reason"), ok: t("pool.delete") });
    if (reason !== null) { await act(() => api.del(`/records/${r.id}`, { reason, version: r.rowVersion }), t("pool.deleted")); void reload(); }
  };
  const n = (step: Step) => [...chosen.values()].filter((c) => fits(step, c.status)).length;
  const waiting = f.status === "waiting" || f.status === "pending" || f.status === "manager_approved";
  const last = [["pool.month", null, null], ["pool.m3", monthsAgo(3), todayStr()], ["pool.m12", monthsAgo(12), todayStr()]] as const;

  return (
    <Page title={t("nav.dataPool")} actions={<>
      <button className="btn2" onClick={() => download(`/records/export${qs(filter)}`).catch(toastErr)}>{t("pool.export")}</button>
      {mgr && approvals && waiting && f.status !== "manager_approved" && <button className="btn2" disabled={busy} onClick={() => everyone("manager")}>{t("pool.allManager")}</button>}
      {approver && approvals && waiting && f.status !== "pending" && <button className="btn" disabled={busy} onClick={() => everyone("final")}>{t("pool.allFinal")}</button>}
    </>}>
      <Card>
        <div className="seg" role="group" aria-label={t("pool.period")}>
          {last.map(([k, a, b]) => <button key={k} className="btn2 sm" aria-pressed={!everything && query.get("from") === a && query.get("to") === b} onClick={() => change({ period: null, from: a, to: b })}>{t(k)}</button>)}
          <button className="btn2 sm" aria-pressed={everything} onClick={() => change({ period: "all", from: null, to: null })}>{t("pool.all")}</button>
        </div>
        <div onChange={() => query.get("page") && setTimeout(() => setQuery({ page: null }), 0)}>
          <RangeFilter from={everything ? "" : from} to={everything ? "" : to}>
            {sel("customer", t("pool.customers"), lk?.customers)}{sel("agent", t("pool.agents"), lk?.agents)}{sel("staff", t("pool.staff"), lk?.staff)}{sel("cashBook", t("pool.books"), lk?.cashBooks)}
            <select aria-label={t("pool.anyStatus")} value={f.status ?? ""} onChange={(e) => change({ status: e.target.value })}>
              <option value="">{t("pool.anyStatus")}</option><option value="waiting">{t("pool.waiting")}</option><option value="pending">{t("pool.pending")}</option><option value="manager_approved">{t("pool.managerOk")}</option><option value="cfo_approved">{t("pool.approved")}</option><option value="rejected">{t("pool.rejected")}</option>
            </select>
            <select aria-label={t("pool.anyKind")} value={f.kind ?? ""} onChange={(e) => change({ kind: e.target.value })}><option value="">{t("pool.anyKind")}</option><option value="entry">{t("pool.kindEntry")}</option><option value="invoice_line">{t("pool.kindInvoice")}</option></select>
            <input type="search" title={t("ui.enterSearch")} placeholder={t("search.button")} aria-label={t("search.button")} defaultValue={f.q ?? ""} key={f.q ?? ""} onKeyDown={(e) => e.key === "Enter" && change({ q: (e.target as HTMLInputElement).value })} />
            <ClearFilters keys={["customer", "agent", "staff", "cashBook", "status", "kind", "q", "page"]} />
          </RangeFilter>
        </div>
        {f.batch && <p className="note">{t("pool.batch")} <button className="lnk" onClick={() => change({ batch: null })}>{t("pool.noBatch")}</button></p>}
        {error && <ErrorBox error={error} />}
        {edit && lk && <RecordEditor key={edit.id + edit.rowVersion} r={edit} onDone={() => { setEdit(null); void reload(); }} />}
        {history && <History r={history} close={() => setHistory(null)} />}
        {data && <div className="row pager" role="status">
          <div className="sumline"><span><b>{t("pool.found", { n: data.total })}</b>{data.rejected > 0 && <> {t("pool.foundRejected", { n: data.rejected })}</>}</span>{([["pool.sumFee", data.totals.amount], ["pool.sumService", data.totals.serviceCharge], ["pool.sumTotal", data.totals.custTotal], ["pool.sumProfit", data.totals.profit]] as const).map(([k, v]) => v !== null && <span key={k}>{t(k)} <b><Money v={v} /></b></span>)}</div>
          <Pager d={data} loading={loading} />
        </div>}
        {lk && <Table className="pool" rows={rows} rowKey={(r) => r.id} cols={[
          ...(mgr ? [{ h: "✓", c: (r: RecordRow) => <input type="checkbox" aria-label={t("pool.choose", { no: r.txnNo })} checked={chosen.has(r.id)} onChange={(e) => pick(r, e.target.checked)} /> }] : []),
          { h: t("pool.date"), c: (r) => <><D v={r.date} /><div className="small muted" title={t("pool.typedAt")}><span className="nowrap">{fmtDT(r.submitDate)}</span></div></> },
          { h: t("pool.no"), c: (r) => r.invoiceId ? <a className="nowrap" href={`#/invoices/${r.invoiceId}`}>{r.txnNo}</a> : <span className="nowrap">{r.txnNo}</span> },
          { h: t("pool.customerAgent"), c: (r) => <>{nameIn(lk.customers, r.customerId)}{r.agentId && <div className="small muted" title={t("pool.agent")}>{nameIn(lk.agents, r.agentId)}</div>}</> },
          { h: t("pool.service"), c: (r) => <>{r.application}{r.applicationNo && <div className="small muted">{r.applicationNo}</div>}</> },
          { h: t("pool.fee"), r: true, c: (r) => <Money v={r.amount} /> },
          { h: t("pool.charge"), r: true, c: (r) => <Money v={r.serviceCharge} /> },
          { h: t("pool.total"), r: true, c: (r) => <Money v={r.custTotal} /> },
          ...(can(...FINANCE) ? [{ h: t("pool.profit"), r: true, c: (r: RecordRow) => <Money v={r.profit ?? 0} /> }] : []),
          { h: t("pool.status"), c: (r) => <><Badge text={t(r.status === "cfo_approved" ? "pool.approved" : r.status === "manager_approved" ? "pool.managerOk" : r.status === "rejected" ? "pool.rejected" : "pool.pending")} tone={r.status === "cfo_approved" ? "green" : r.status === "rejected" ? "red" : "amber"} />{r.status === "rejected" && r.rejectReason && <div className="small muted">{r.rejectReason}</div>}</> },
          { h: "", c: (r) => (
            <span className="row actions">
              {mayChange(r) && <button className="lnk" onClick={() => { setEdit(r); window.scrollTo(0, 0); }}>{t("pool.edit")}</button>}
              {mgr && (r.status === "pending" || (r.status === "manager_approved" && approver)) && <button className="lnk" onClick={() => approve(r)}>{t("pool.approve")}</button>}
              {approvals && (r.status === "cfo_approved" ? approver : r.status === "manager_approved" && mgr) && <button className="lnk" onClick={() => one(r, "reopen")}>{t("pool.reopen")}</button>}
              {mayReject(r) && <button className="lnk red" onClick={() => one(r, "reject")}>{t("pool.reject")}</button>}
              {mgr && r.status === "rejected" && <button className="lnk" onClick={() => restore(r)}>{t("pool.restore")}</button>}
              {mgr && mayChange(r) && !r.invoiceId && <button className="lnk red" onClick={() => remove(r)}>{t("pool.delete")}</button>}
              {mgr && <button className="lnk" onClick={() => { setHistory(r); window.scrollTo(0, 0); }}>{t("pool.history")}</button>}
            </span>
          ) },
        ]} />}
        {mgr && rows && rows.length > 0 && <div className={"row sel" + (chosen.size ? " on" : "")}>
          <button className="btn2 sm" onClick={() => { const on = !pageChosen; setChosen((c) => { const x = new Map(c); for (const r of rows) if (on) x.set(r.id, { version: r.rowVersion, total: r.custTotal, status: r.status, no: r.txnNo }); else x.delete(r.id); return x; }); }}>{t(pageChosen ? "pool.unchoosePage" : "pool.choosePage")}</button>
          {chosen.size > 0 && <>
            <b>{t("pool.chosen", { n: chosen.size })}</b>
            {approvals && n("manager") > 0 && <button className="btn2 sm" disabled={busy} onClick={() => decide("manager", chosen, "")}>{t("pool.approveN", { n: n("manager") })}</button>}
            {approvals && approver && n("final") > 0 && <button className="btn sm" disabled={busy} onClick={() => decide("final", chosen, "")}>{t("pool.finalN", { n: n("final") })}</button>}
            <button className="btn2 sm" disabled={busy} onClick={() => decide("reject", chosen, "")}>{t("pool.reject")}</button>
            {approvals && n("reopen") > 0 && <button className="btn2 sm" disabled={busy} onClick={() => decide("reopen", chosen, "")}>{t("pool.reopen")}</button>}
            <button className="lnk" onClick={() => setChosen(new Map())}>{t("pool.clearChoice")}</button>
          </>}
        </div>}
        {data && data.pages > 1 && <div className="row pager"><span /><Pager d={data} loading={loading} /></div>}
      </Card>
    </Page>
  );
}

function Pager({ d, loading }: { d: PageOf; loading: boolean }) {
  if (d.pages < 2) return null;
  const to = (p: number) => setQuery({ page: p === 1 ? null : String(p) });
  return <span className="row"><button className="btn2 sm" disabled={loading || d.page <= 1} onClick={() => to(d.page - 1)}>{t("pool.prev")}</button>{t("pool.page", { page: d.page, pages: d.pages })}<button className="btn2 sm" disabled={loading || d.page >= d.pages} onClick={() => to(d.page + 1)}>{t("pool.next")}</button></span>;
}

const ACTIONS: Record<string, Key> = { added: "hist.added", modified: "hist.modified", deleted: "hist.deleted", approved: "hist.approved", approved_final: "hist.final", rejected: "hist.rejected", reopened: "hist.reopened", approval_cancelled: "hist.cancelled", deleted_because: "hist.deleted" };
const show = (v: unknown) => v === null || v === undefined || v === "" ? "—" : typeof v === "object" ? JSON.stringify(v) : String(v);
/** Who did what, from the audit log. Links to other records are left out: their ids say nothing to a person. */
function History({ r, close }: { r: RecordRow; close: () => void }) {
  const { data, error } = useApi<{ id: string; createdAt: string; action: string; user: string; changes: Record<string, unknown> }[]>(`/records/${r.id}/history`);
  const text = (h: { action: string; changes: Record<string, unknown> }) => h.action === "modified"
    ? Object.entries(h.changes).filter(([k]) => !/(Id|By|At|Snapshot)$/.test(k)).map(([k, v]) => { const c = v as { from: unknown; to: unknown }; return `${k}: ${show(c.from)} → ${show(c.to)}`; }).join(" · ")
    : show(h.changes.reason ?? "").replace("—", "");
  return (
    <Card title={t("hist.title", { no: r.txnNo })} actions={<button className="btn2 sm" onClick={close}>{t("search.close")}</button>}>
      {error ? <ErrorBox error={error} /> : <Table rows={data} rowKey={(h) => h.id} cols={[{ h: t("hist.when"), c: (h) => fmtDT(h.createdAt) }, { h: t("hist.who"), c: (h) => h.user }, { h: t("hist.what"), c: (h) => t(ACTIONS[h.action] ?? "hist.modified") }, { h: t("hist.detail"), c: (h) => <span className="small">{text(h)}</span> }]} />}
    </Card>
  );
}

function RecordEditor({ r, onDone }: { r: RecordRow; onDone: () => void }) {
  const lk = useLookups()!;
  const [v, setV] = useState({ ...r });
  const [vatTyped, setVatTyped] = useState(false);
  const inv = !!r.invoiceId;
  const { can, has, role } = useAuth();
  const [overrideReason, setReason] = useState("");
  const auto = lk.settings.autoRules, locked = auto && !can(...MANAGERS);
  const moved = (["date", "customerId", "agentId", "application", "amount"] as const).some((k) => (v[k] || null) !== (r[k] || null));
  const typed = v.agentCommission !== r.agentCommission || v.agentFee !== r.agentFee || (!inv && (v.cusDiscount !== r.cusDiscount || v.serviceCharge !== r.serviceCharge));
  const answer = useRuleAnswer(auto && (moved || typed), { service: v.application, amount: v.amount, date: v.date, agentId: v.agentId || null, customerId: v.customerId || null });
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { if (answer && !answer.problem && moved) setV((o) => ({ ...o, ...ruled(answer), cusDiscount: inv ? o.cusDiscount : answer.discount ?? 0, serviceCharge: inv ? o.serviceCharge : answer.serviceCharge ?? o.serviceCharge })); }, [answer]);
  const used = r.ruleSnapshot ? JSON.parse(r.ruleSnapshot) as { service: string; notes: string[]; changed: { reason: string } | null } : null;
  const set = (p: Partial<RecordRow>) => setV({ ...v, ...p });
  // the server works it out the same way; here it is only shown before saving
  const was = r2(r.serviceCharge - r.cusDiscount), net = r2(v.serviceCharge - v.cusDiscount), today = lk.settings.vatRate;
  const vat = vatTyped ? v.vatAmount : !r.vatAmount || was === net || was <= 0 ? r.vatAmount : r2(net * (r2(was * today / 100) === r.vatAmount ? today : r2(r.vatAmount / was * 100)) / 100);
  const n = (k: keyof RecordRow, l: string, locked = false) => <label>{l}<input type="number" step="0.01" disabled={locked} value={v[k] as number} onChange={(e) => set({ [k]: num(e.target.value) } as Partial<RecordRow>)} /></label>;
  const save = async () => {
    const saved = await saveWithCredit(role, (creditReason) => api.put<object>(`/records/${r.id}`, { ...v, vatAmount: vatTyped ? v.vatAmount : null, customerId: v.customerId || null, staffId: v.staffId || null, agentId: v.agentId || null, cashBookId: v.cashBookId || null, overrideReason, creditReason, version: r.rowVersion }));
    if (saved) { toastOk(t("pool.savedOne")); onDone(); }
  };
  return (
    <Card title={t("pool.editTitle", { no: r.txnNo, service: r.application })}>
      {inv && <p className="note">{t("pool.editInvoice")}</p>}
      {r.status === "manager_approved" && lk.settings.approvals && <p className="note">{t("pool.editCancels")}</p>}
      <form className="form g4" onSubmit={(e) => { e.preventDefault(); void save(); }}>
        <label>{t("pool.date")}<input type="date" disabled={inv} value={v.date} onChange={(e) => set({ date: e.target.value })} /></label>
        <label>{t("pool.customer")}<select disabled={inv} value={v.customerId ?? ""} onChange={(e) => set({ customerId: e.target.value })}><option value="">—</option>{live(lk.customers, v.customerId ?? "").map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        <label>{t("pool.service")}<input disabled={inv} value={v.application} onChange={(e) => set({ application: e.target.value })} /></label>
        <label>{t("bulk.applicationNo")}<input disabled={inv} value={v.applicationNo} onChange={(e) => set({ applicationNo: e.target.value })} /></label>
        {n("amount", t("pool.fee"), inv)}{n("serviceCharge", t("pool.serviceCharge"), inv)}{n("cusDiscount", t("bulk.cusDiscount"), inv || locked)}
        <label>{t("bulk.vat")}<input type="number" step="0.01" disabled={inv} value={vat} onChange={(e) => { setVatTyped(true); set({ vatAmount: num(e.target.value) }); }} />{!inv && vat !== r.vatAmount && !vatTyped && <small className="muted">{t("pool.vatNew", { old: money(r.vatAmount) })}</small>}</label>
        <label>{t("bulk.cashBookId")}<select value={v.cashBookId ?? ""} onChange={(e) => set({ cashBookId: e.target.value })}><option value="">—</option>{live(lk.cashBooks, v.cashBookId ?? "").map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        <label>{t("pool.agent")}<select value={v.agentId ?? ""} onChange={(e) => set({ agentId: e.target.value })}><option value="">—</option>{live(lk.agents, v.agentId ?? "").map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select></label>
        {n("agentCommission", t("pool.commission"), locked)}{n("agentFee", t("bulk.agentFee"), locked)}
        <label>{t("bulk.staffId")}<select value={v.staffId ?? ""} onChange={(e) => set({ staffId: e.target.value })}><option value="">—</option>{live(lk.staff, v.staffId ?? "").map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
        <RuleNote answer={answer} differs={!!answer && differs(answer, { agentCommission: v.agentCommission, agentFee: v.agentFee, cusDiscount: inv ? undefined : v.cusDiscount, serviceCharge: inv ? undefined : v.serviceCharge })} reason={overrideReason} setReason={setReason} />
        {used && !answer && <p className="wide small muted">{t("rule.savedWith", { service: used.service })} {used.notes?.join(" ")} {used.changed && t("rule.savedOther", { reason: used.changed.reason })}</p>}
        <div className="wide row"><button className="btn">{t("ui.save")}</button><button type="button" className="btn2" onClick={onDone}>{t("ui.cancel")}</button></div>
      </form>
      {has("documents") && <People r={r} lk={lk} onDone={onDone} />}
    </Card>
  );
}

/** Who the work is for and which PRO brought it. No amounts, so it stays possible after the first approval. */
function People({ r, lk, onDone }: { r: RecordRow; lk: Lookups; onDone: () => void }) {
  const employees = useEmployees(true);
  const [v, setV] = useState({ beneficiaryId: r.beneficiaryId ?? "", representativeId: r.representativeId ?? "" });
  const mine = lk.companies.filter((c) => c.customerId === r.customerId);
  const open = lk.companies.filter((c) => c.customerId === null);
  const company = (id: string) => [...mine, ...open].find((c) => c.id === id);
  const people = employees.filter((e) => e.id === r.beneficiaryId || (!e.archivedAt && company(e.companyId)));
  const pros = lk.representatives.filter((p) => p.id === r.representativeId || (!p.archived && p.isPro && r.customerId && (p.customerIds.includes(r.customerId) || mine.some((c) => p.companyIds.includes(c.id)))));
  return (
    <form className="form g4" style={{ marginTop: 14 }} onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.put(`/records/${r.id}/people`, { beneficiaryId: v.beneficiaryId || null, representativeId: v.representativeId || null }), t("people.saved"))) onDone(); }}>
      <label>{t("people.employee")}<select value={v.beneficiaryId} onChange={(e) => setV({ ...v, beneficiaryId: e.target.value })}><option value="">—</option>{people.map((e) => <option key={e.id} value={e.id}>{e.name} · {nameIn(lk.companies, e.companyId)}</option>)}</select></label>
      <label>{t("people.pro")}<select value={v.representativeId} onChange={(e) => setV({ ...v, representativeId: e.target.value })}><option value="">—</option>{pros.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
      <div><button className="btn2">{t("people.save")}</button></div>
    </form>
  );
}
