import { useEffect, useMemo, useState, type FormEvent } from "react";
import { ApiError, api, download, qs } from "../api";
import { CreditNote, ask, saveWithCredit } from "../ask";
import { t } from "../i18n";
import { FINANCE, MANAGERS, act, daysUntil, fmtDT, fmtDate, go, invalidateLookups, live, lossText, money, nameIn, num, r2, serviceNames, setQuery, todayStr, toastErr, toastOk, useApi, useAuth, useLookups, useRoute, waLink, type Settings } from "../lib";
import { Badge, Card, ClearFilters, D, ErrorBox, Loading, Money, Must, Page, Part, RangeFilter, Table, Tabs, sum, useRange } from "../ui";
import { APPROVERS, OFFICE } from "../nav";
import { EmployeeSelect } from "./Bulk";
import { RuleNote, askRules, useRuleAnswer, type RuleAnswer } from "./Rules";

// ---------------- types ----------------
export interface RecordRow {
  id: string; kind: string; txnNo: string; date: string; submitDate: string; customerId: string | null; staffId: string | null; application: string; applicationNo: string;
  amount: number; cashBookId: string | null; agentId: string | null; cusDiscount: number; serviceCharge: number; vatAmount: number;
  agentCommission: number; agentFee: number; status: string; rejectReason: string; invoiceId: string | null; workStatus: string | null;
  completedOn: string | null; dueDate: string | null; expiryDate: string | null; custTotal: number; profit: number | null; recognizedProfit: number | null;
  customerCard: boolean; agentCard: boolean; ruleSnapshot: string | null; beneficiaryId: string | null; representativeId: string | null; rowVersion: number;
}
interface Line { id?: string; description: string; applicationNo: string; qty: number; govFee: number; serviceFee: number; discount: number; vat?: number; expiryDate: string | null; dueDate: string | null; beneficiaryId?: string | null }
export interface Employee { id: string; name: string; companyId: string; archivedAt: string | null }
/** The employees of customer companies; empty when the plan has no documents. */
const NONE: Employee[] = [];
export const useEmployees = (on: boolean) => useApi<Employee[]>(on ? "/company-employees" : null).data ?? NONE;
interface Invoice {
  id: string; kind: string; no: string; status: string; date: string; customerId: string | null; walkIn: string; staffId: string | null; vatApplicable: boolean;
  vatInclusive: boolean; vatRate: number; note: string; dueDate: string | null; serviceSubtotal: number; govSubtotal: number; discountTotal: number; vat: number;
  total: number; lines: Line[]; fromQuoteId: string | null; convertedToId: string | null; enquiryId: string | null; rowVersion: number; revision: number; statusReason: string;
}
interface InvoiceDetail {
  invoice: Invoice; state: { total: number; paid: number; outstanding: number } | null;
  customer: { id: string; name: string; phone: string; address: string; vatTrn: string; email: string } | null;
  /** as they were when the document was made */
  billTo: { name: string; vatTrn: string; address: string } | null;
  records: RecordRow[]; payments: { id: string; no: string; date: string; amount: number; into: string; allocated: number }[]; settings: Settings;
  rejectedLines: { lineId: string; reason: string }[]; people: Record<string, string>; versions: { id: string; revision: number; createdAt: string; reason: string; savedByName: string }[];
}
const statusTone = (s: string) => (s === "Paid" || s === "Converted" ? "green" : s === "Cancelled" || s === "Closed" ? "grey" : s === "Part paid" ? "blue" : "amber") as "green";

// ---------------- invoice list ----------------
export function InvoiceList({ kind }: { kind: string }) {
  const { query } = useRoute();
  const { from, to } = useRange(todayStr().slice(0, 5) + "01-01");
  const status = query.get("status") ?? "";
  const q = query.get("q") ?? "";
  const customer = query.get("customer") ?? "";
  const lk = useLookups();
  const filter = qs({ kind, from, to, status, q, customer });
  const { data, error } = useApi<{ id: string; no: string; date: string; customer: string; total: number; label: string; paid: number; outstanding: number; workDone: number; lines: number; statusReason: string }[]>(`/invoices${filter}`);
  const quote = kind === "quotation";
  return (
    <Page title={quote ? "Quotations" : "Invoices"} actions={<>
      <button className="btn2" onClick={() => download(`/invoices/export${filter}`).catch(toastErr)}>{t("pool.export")}</button>
      <a className="btn" href={`#/invoices/new?kind=${kind}`}>New {quote ? "quotation" : "invoice"}</a>
    </>}>
      <Card>
        <RangeFilter from={from} to={to}>
          <select aria-label={t("inv.status")} value={status} onChange={(e) => setQuery({ status: e.target.value })}>
            <option value="">{t("inv.anyStatus")}</option>
            {(quote ? ["Draft", "Converted", "Closed", "Cancelled"] : ["Unpaid", "Part paid", "Paid", "Cancelled"]).map((s) => <option key={s}>{s}</option>)}
          </select>
          <select aria-label={t("pool.customers")} value={customer} onChange={(e) => setQuery({ customer: e.target.value })}><option value="">{t("pool.customers")}</option>{lk?.customers.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
          <input key={q} type="search" aria-label={t("search.button")} title={t("ui.enterSearch")} placeholder="Search no. or customer" defaultValue={q} onKeyDown={(e) => e.key === "Enter" && setQuery({ q: (e.target as HTMLInputElement).value })} />
          <ClearFilters keys={["status", "customer", "q", "from", "to"]} />
        </RangeFilter>
        {error && <ErrorBox error={error} />}
        <Table rows={data} onRow={(r) => go(`/invoices/${r.id}`)} empty="No documents in this period." cols={[
          { h: "No", c: (r) => <b>{r.no}</b> },
          { h: "Date", c: (r) => <D v={r.date} /> },
          { h: "Customer", c: (r) => r.customer },
          { h: "Total", r: true, c: (r) => <Money v={r.total} />, total: (rs) => sum(rs.filter((x) => x.label !== "Cancelled"), (x) => x.total) },
          ...(quote ? [] : [
            { h: "Paid", r: true, c: (r: { paid: number }) => <Money v={r.paid} /> },
            { h: "Due", r: true, c: (r: { outstanding: number }) => <Money v={r.outstanding} />, total: (rs: { outstanding: number }[]) => sum(rs, (x) => x.outstanding) },
            { h: "Work", c: (r: { workDone: number; lines: number }) => <span className="muted">{r.workDone}/{r.lines} done</span> },
          ]),
          { h: "Status", c: (r) => <><Badge text={r.label} tone={statusTone(r.label)} />{r.statusReason && <div className="small muted">{r.statusReason}</div>}</> },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- invoice form ----------------
const blankLine = (): Line => ({ description: "", applicationNo: "", qty: 1, govFee: 0, serviceFee: 0, discount: 0, expiryDate: null, dueDate: null, beneficiaryId: null });

export function InvoiceForm({ id, kind: kindProp }: { id?: string; kind: string }) {
  const lk = useLookups();
  const { query } = useRoute();
  const existing = useApi<InvoiceDetail>(id ? `/invoices/${id}` : null);
  const [kind, setKind] = useState(kindProp || "invoice");
  const [head, setHead] = useState({ date: todayStr(), customerId: query.get("customer") ?? "", walkIn: "", staffId: "", note: "", dueDate: "", vatApplicable: true, vatInclusive: false });
  const [lines, setLines] = useState<Line[]>([blankLine()]);
  const [paid, setPaid] = useState(0);
  const [paidInto, setPaidInto] = useState("");
  const [busy, setBusy] = useState(false);
  const [why, setWhy] = useState({ reason: "", overrideReason: "" });
  const { has, role, can } = useAuth();
  const employees = useEmployees(has("documents"));

  useEffect(() => {
    const inv = existing.data?.invoice;
    if (!inv) return;
    setKind(inv.kind);
    setHead({ date: inv.date, customerId: inv.customerId ?? "", walkIn: inv.walkIn, staffId: inv.staffId ?? "", note: inv.note, dueDate: inv.dueDate ?? "", vatApplicable: inv.vatApplicable, vatInclusive: false });
    setLines(inv.lines.map((l) => ({ ...l })));
  }, [existing.data]);
  useEffect(() => { if (lk && !id) setHead((h) => ({ ...h, vatInclusive: lk.settings.vatInclusive })); }, [lk, id]);

  // an issued invoice keeps its own VAT rate and choice, also when the settings or the customer change later
  const issued = existing.data?.invoice.kind === "invoice" ? existing.data.invoice : null;
  const rate = issued?.vatRate ?? lk?.settings.vatRate ?? 5;
  const customer = lk?.customers.find((c) => c.id === head.customerId);
  const vatOn = head.vatApplicable && (customer && customer.id !== issued?.customerId ? customer.vatApplicable : true);
  const totals = useMemo(() => {
    let service = 0, gov = 0, disc = 0, vat = 0;
    for (const l of lines) {
      if (!l.description.trim()) continue;
      const sf = head.vatInclusive && vatOn ? l.serviceFee / (1 + rate / 100) : l.serviceFee;
      const d = head.vatInclusive && vatOn ? l.discount / (1 + rate / 100) : l.discount;
      service += l.qty * sf; gov += l.qty * l.govFee; disc += d;
      if (vatOn) vat += r2((l.qty * sf - d) * rate / 100);
    }
    return { service: r2(service), gov: r2(gov), disc: r2(disc), vat: r2(vat), total: r2(service - disc + vat + gov) };
  }, [lines, head.vatInclusive, vatOn, rate]);

  const setLine = (i: number, patch: Partial<Line>) => setLines((ls) => ls.map((l, j) => (j === i ? { ...l, ...patch } : l)));
  // the price of the rules is filled in when a service was typed; other values need a manager and a reason
  const byRule = async (i: number) => {
    const l = lines[i];
    if (!lk?.settings.autoRules || !l.description.trim()) return;
    const a = await askRules({ service: l.description, amount: r2(l.qty * l.govFee), date: head.date, customerId: head.customerId || null }).catch(() => null);
    if (a && !a.problem && a.serviceId) setLine(i, { serviceFee: a.serviceCharge ?? l.serviceFee, discount: a.discount ?? 0 });
  };
  const addPackage = (pid: string) => {
    const p = lk?.packages.find((x) => x.id === pid);
    if (!p) return;
    setLines((ls) => [...ls.filter((l) => l.description.trim()), ...p.steps.map((s) => ({ ...blankLine(), description: s.description, govFee: s.govFee, serviceFee: s.serviceCharge }))]);
  };

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    const body = {
      kind, date: head.date, customerId: head.customerId || null, walkIn: head.walkIn, staffId: head.staffId || null,
      vatApplicable: vatOn, vatInclusive: head.vatInclusive, note: head.note, dueDate: head.dueDate || null, enquiryId: query.get("enquiry"),
      lines: lines.map((l) => ({ ...l, qty: Number(l.qty) || 1, expiryDate: l.expiryDate || null, dueDate: l.dueDate || null })), paid, paidInto: paidInto || null, version: existing.data?.invoice.rowVersion, reason: why.reason || null, overrideReason: why.overrideReason || null,
    };
    const inv = await saveWithCredit(role, (creditReason) => id ? api.put<Invoice>(`/invoices/${id}`, { ...body, creditReason }) : api.post<Invoice>("/invoices", { ...body, creditReason }));
    setBusy(false);
    if (inv) { invalidateLookups(); go(`/invoices/${inv.id}`); }
  };

  if (!lk || (id && !existing.data)) return <Page title="Invoice">{existing.error ? <ErrorBox error={existing.error} /> : <Loading />}</Page>;
  const debitBooks = lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);
  return (
    <Page at={kind === "quotation" ? "/invoices?kind=quotation" : "/invoices"} title={id ? `Edit ${existing.data?.invoice.no}` : kind === "quotation" ? "New quotation" : "New invoice"}>
      <form onSubmit={submit}>
        <Card title={t("inv.partHead")}>
          <div className="form g4">
            <label><Must>Date</Must><input type="date" required value={head.date} onChange={(e) => setHead({ ...head, date: e.target.value })} /></label>
            <label>Customer
              <select value={head.customerId} onChange={(e) => { setHead({ ...head, customerId: e.target.value }); setLines((ls) => ls.map((l) => ({ ...l, beneficiaryId: null }))); }}>
                <option value="">Walk-in customer</option>
                {live(lk.customers, head.customerId).map((c) => <option key={c.id} value={c.id}>{c.name}{c.onHold ? " (on hold)" : ""}</option>)}
              </select>
            </label>
            {!head.customerId && <label>Walk-in name<input value={head.walkIn} onChange={(e) => setHead({ ...head, walkIn: e.target.value })} /></label>}
            <label>Staff
              <select value={head.staffId} onChange={(e) => setHead({ ...head, staffId: e.target.value })}>
                <option value="">—</option>{lk.staff.filter((s) => s.status === "active").map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
              </select>
            </label>
            <label>Due date<input type="date" value={head.dueDate} onChange={(e) => setHead({ ...head, dueDate: e.target.value })} /></label>
            <label className="check"><input type="checkbox" checked={head.vatApplicable} onChange={(e) => setHead({ ...head, vatApplicable: e.target.checked })} /> Charge VAT ({rate}%) on service charge</label>
            {head.vatApplicable && <label className="check"><input type="checkbox" checked={head.vatInclusive} onChange={(e) => setHead({ ...head, vatInclusive: e.target.checked })} /> Service charge I type includes VAT</label>}
            {kind === "invoice" && <CreditNote customerId={head.customerId} extra={r2(totals.total - (issued && issued.customerId === head.customerId ? issued.total : 0))} />}
            {customer && !customer.vatApplicable && <div className="muted small">This customer is set as no-VAT.</div>}
          </div>
        </Card>
        <Card title="Services" actions={lk.packages.length > 0 && (
          <select aria-label={t("nav.packages")} value="" onChange={(e) => addPackage(e.target.value)}><option value="">+ Add a package…</option>{lk.packages.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select>
        )}>
          <div className="table-wrap">
            <table className="lines">
              <thead><tr><th>Service</th><th>Application no</th><th className="r">Qty</th><th className="r">Govt fee</th><th className="r">Service charge</th><th className="r">Discount</th><th>{t("inv.lineDue")}</th><th>{t("inv.lineExpiry")}</th>{has("documents") && <th>{t("people.employee")}</th>}<th></th></tr></thead>
              <tbody>
                {lines.map((l, i) => (
                  <tr key={i}>
                    <td className="w-desc"><input list="services" aria-label={`${t("pool.service")} ${i + 1}`} value={l.description} onChange={(e) => setLine(i, { description: e.target.value })} onBlur={() => { if (l.description !== existing.data?.invoice.lines.find((x) => x.id === l.id)?.description) void byRule(i); }} placeholder="e.g. Visa renewal" /></td>
                    <td><input aria-label={`${t("bulk.applicationNo")} ${i + 1}`} value={l.applicationNo} onChange={(e) => setLine(i, { applicationNo: e.target.value })} /></td>
                    <td className="w-qty"><input type="number" min="1" step="1" aria-label={`${t("inv.qty")} ${i + 1}`} value={l.qty} onChange={(e) => setLine(i, { qty: num(e.target.value) })} /></td>
                    <td className="w-num"><input type="number" step="0.01" aria-label={`${t("bulk.amount")} ${i + 1}`} value={l.govFee} onChange={(e) => setLine(i, { govFee: num(e.target.value) })} /></td>
                    <td className="w-num"><input type="number" step="0.01" aria-label={`${t("bulk.serviceCharge")} ${i + 1}`} value={l.serviceFee} onChange={(e) => setLine(i, { serviceFee: num(e.target.value) })} /></td>
                    <td className="w-num"><input type="number" step="0.01" aria-label={`${t("bulk.cusDiscount")} ${i + 1}`} value={l.discount} onChange={(e) => setLine(i, { discount: num(e.target.value) })} /></td>
                    <td className="w-date"><input type="date" aria-label={`${t("inv.lineDue")} ${i + 1}`} value={l.dueDate ?? ""} onChange={(e) => setLine(i, { dueDate: e.target.value || null })} /></td>
                    <td className="w-date"><input type="date" aria-label={`${t("inv.lineExpiry")} ${i + 1}`} value={l.expiryDate ?? ""} onChange={(e) => setLine(i, { expiryDate: e.target.value || null })} /></td>
                    {has("documents") && <td><EmployeeSelect label={`${t("people.employee")} ${i + 1}`} employees={employees} lk={lk} customerId={head.customerId} value={l.beneficiaryId ?? ""} onChange={(x) => setLine(i, { beneficiaryId: x || null })} /></td>}
                    <td><button type="button" className="lnk red" aria-label={t("bulk.remove", { n: i + 1 })} onClick={() => setLines(lines.length > 1 ? lines.filter((_, j) => j !== i) : [blankLine()])}>✕</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
            <datalist id="services">{serviceNames(lk).map((s) => <option key={s} value={s} />)}</datalist>
          </div>
          <button type="button" className="btn2 sm" onClick={() => setLines([...lines, blankLine()])}>+ Add line</button>
          <table className="totals">
            <tbody>
              <tr><td>Service charge</td><td className="r"><Money v={totals.service} /></td></tr>
              {totals.disc > 0 && <tr><td>Discount</td><td className="r">−<Money v={totals.disc} /></td></tr>}
              {vatOn && <tr><td>VAT {rate}%</td><td className="r"><Money v={totals.vat} /></td></tr>}
              <tr><td>Government fees</td><td className="r"><Money v={totals.gov} /></td></tr>
              <tr className="grand"><td>Total</td><td className="r"><Money v={totals.total} /></td></tr>
            </tbody>
          </table>
        </Card>
        <Card title={t(!id && kind === "invoice" ? "inv.partPay" : "inv.partNote")}>
          <div className="form g3">
            <label className="wide">Note<textarea rows={2} value={head.note} onChange={(e) => setHead({ ...head, note: e.target.value })} /></label>
            {!id && kind === "invoice" && <>
              <label>Paid now<input type="number" step="0.01" min="0" value={paid} onChange={(e) => setPaid(num(e.target.value))} /></label>
              {paid > 0 && <label><Must>Paid into</Must><select required value={paidInto} onChange={(e) => setPaidInto(e.target.value)}><option value="">Choose…</option>{debitBooks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>}
            </>}
            {id && <label className="wide">{t("inv.why")}<input maxLength={300} value={why.reason} onChange={(e) => setWhy({ ...why, reason: e.target.value })} /></label>}
            {lk.settings.autoRules && can(...MANAGERS) && <label className="wide">{t("rule.invoiceReason")}<input maxLength={300} value={why.overrideReason} onChange={(e) => setWhy({ ...why, overrideReason: e.target.value })} /></label>}
          </div>
        </Card>
        <div className="bar-foot">
          <span className="total">Total<b><Money v={totals.total} /></b></span>
          <button type="button" className="btn2" onClick={() => history.back()}>Cancel</button>
          <button className="btn" disabled={busy}>{busy ? "Saving…" : id ? "Save changes" : kind === "quotation" ? "Save quotation" : "Save invoice"}</button>
        </div>
      </form>
    </Page>
  );
}

// ---------------- invoice view / print ----------------
export function InvoiceView({ id }: { id: string }) {
  const { can, role } = useAuth();
  const { query } = useRoute();
  const lk = useLookups();
  const { data, error, reload } = useApi<InvoiceDetail>(`/invoices/${id}`);
  const [payAmt, setPayAmt] = useState(0);
  const [payInto, setPayInto] = useState("");
  // an earlier version, shown as it was
  const versionId = query.get("version");
  const earlier = useApi<{ revision: number; createdAt: string; reason: string; savedByName: string; document: Omit<Invoice, "fromQuoteId" | "convertedToId" | "enquiryId" | "rowVersion" | "statusReason"> & { billToName: string; billToTrn: string } }>(versionId ? `/invoices/${id}/versions/${versionId}` : null);
  if (earlier.error) return <Page title="Invoice"><ErrorBox error={earlier.error} /></Page>;
  if (versionId && !earlier.data) return <Page title="Invoice"><Loading /></Page>;
  if (error) return <Page title="Invoice"><ErrorBox error={error} /></Page>;
  if (!data || !lk) return <Page title="Invoice"><Loading /></Page>;
  const old = versionId ? earlier.data! : null;
  const { customer, settings: s } = data;
  const inv: Invoice = old ? { ...data.invoice, ...old.document } : data.invoice;
  const state = old ? null : data.state;
  const billTo = old && old.document.billToName ? { name: old.document.billToName, vatTrn: old.document.billToTrn, address: "" } : data.billTo;
  const rejected = new Map(old ? [] : data.rejectedLines.map((x) => [x.lineId, x.reason]));
  const lineTotal = (l: Line) => l.qty * (l.govFee + l.serviceFee) - l.discount + (l.vat ?? 0);
  const rejectedTotal = r2(sum(inv.lines.filter((l) => rejected.has(l.id ?? "")), lineTotal));
  const closed = inv.status === "closed";
  const approvals = lk.settings.approvals && !old;
  const locked = approvals && data.records.some((r) => r.status === "cfo_approved"), first = approvals && !locked && data.records.some((r) => r.status === "manager_approved");
  const convert = async () => {
    const send = (acceptTotal?: number) => saveWithCredit(role, async (creditReason) => {
      try { return await api.post<Invoice>(`/invoices/${id}/convert`, { version: data.invoice.rowVersion, creditReason, acceptTotal }); } catch (e) {
        if (!(e instanceof ApiError) || e.code !== "total_changed") throw e;
        return { changed: e.message, total: e.value };
      }
    });
    let n = await send();
    if (n && "changed" in n) {
      if ((await ask({ title: t("inv.totalTitle"), text: n.changed, ok: t("inv.totalOk") })) === null) return;
      n = await send(n.total);
    }
    if (n && "id" in n) go(`/invoices/${n.id}`);
  };
  const cancel = async () => {
    const reason = await ask({ title: t("inv.cancelTitle", { no: inv.no }), text: t(quote ? "inv.cancelQuote" : "inv.cancelText"), reason: t("set.reason"), ok: t("inv.cancel") });
    if (reason !== null) { await act(() => api.post(`/invoices/${id}/void`, { reason, version: inv.rowVersion }), t("inv.cancelled")); void reload(); }
  };
  const close = async () => {
    const reason = await ask({ title: t("inv.closeTitle", { no: inv.no }), text: t("inv.closeText"), reason: t("inv.closeReason"), ok: t("inv.close") });
    if (reason !== null) { await act(() => api.post(`/invoices/${id}/close`, { reason, version: inv.rowVersion }), t("inv.closed")); void reload(); }
  };
  const unlock = async () => {
    const rows = data.records.filter((r) => r.status === "cfo_approved" || r.status === "manager_approved");
    const reason = await ask({ title: t("pool.reopenTitle", { n: rows.length }), text: t("inv.unlockText"), reason: t("set.reason"), ok: t("pool.reopen") });
    if (reason !== null) { await act(() => api.post("/records/review", { step: "reopen", reason, rows: rows.map((r) => ({ id: r.id, version: r.rowVersion })) }), t("pool.reopenDone", { n: rows.length })); void reload(); }
  };
  const quote = inv.kind === "quotation";
  const voided = inv.status === "void";
  const custCardGov = old ? 0 : data.records.filter((r) => r.customerCard).reduce((a, r) => a + r.amount, 0);
  const debitBooks = lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);

  return (
    <Page at={quote ? "/invoices?kind=quotation" : "/invoices"} title={`${quote ? "Quotation" : "Invoice"} ${inv.no}`} actions={<>
      {old && <a className="btn2" href={`#/invoices/${id}`}>{t("inv.present")}</a>}
      {!old && !voided && !closed && inv.status !== "converted" && !locked && (!first || can(...MANAGERS)) && <a className="btn2" href={`#/invoices/${id}/edit`}>Edit</a>}
      {locked && can(...APPROVERS) && <button className="btn2" onClick={unlock}>{t("inv.unlock")}</button>}
      {!old && quote && inv.status === "draft" && <><button className="btn" onClick={convert}>Convert to invoice</button><button className="btn2" onClick={close}>{t("inv.close")}</button></>}
      {!old && closed && <button className="btn2" onClick={() => act(() => api.post(`/invoices/${id}/reopen`, { version: inv.rowVersion }), t("inv.openedAgain")).then(reload)}>{t("inv.openAgain")}</button>}
      <button className="btn2" onClick={() => window.print()}>Print / PDF</button>
      {customer?.phone && !voided && !closed && !old && <a className="btn2" target="_blank" rel="noreferrer" href={waLink(customer.phone,
        quote
          ? `Dear ${customer.name}, here is our quotation ${inv.no} from ${s.businessName}: ${s.currency} ${money(state?.total ?? 0)}. Please let us know to go ahead. Thank you.`
          : `Dear ${customer.name}, invoice ${inv.no} from ${s.businessName}: ${s.currency} ${money(state?.total ?? 0)}${state && state.outstanding > 0.005 ? `, balance due ${s.currency} ${money(state.outstanding)}` : ", fully paid"}. Thank you.`)}>WhatsApp</a>}
      {!old && !voided && !closed && inv.status !== "converted" && can(...(locked ? APPROVERS : MANAGERS)) && <button className="btn2" onClick={cancel}>{t("inv.cancel")}</button>}
    </>}>
      {voided && <div className="err-box">This {quote ? "quotation" : "invoice"} is cancelled.{inv.statusReason && ` ${t("inv.because", { reason: inv.statusReason })}`}</div>}
      {closed && !old && <div className="note">{t("inv.isClosed")} {t("inv.because", { reason: inv.statusReason })}</div>}
      {old && <div className="note">{t("inv.isOld", { n: old.revision, date: fmtDT(old.createdAt), who: old.savedByName })} {old.reason && t("inv.because", { reason: old.reason })}</div>}
      {locked && <div className="note noprint">{t("inv.isLocked")}</div>}
      {inv.convertedToId && <div className="note">Converted to an invoice: <a href={`#/invoices/${inv.convertedToId}`}>open it</a>.</div>}
      <div className="doc">
        <div className="doc-head">
          <div>
            <div style={{ fontSize: 18, fontWeight: 700 }}>{s.businessName}</div>
            {s.tradeName && <div>{s.tradeName}</div>}
            <div className="small" style={{ whiteSpace: "pre-line" }}>{s.address}</div>
            <div className="small">{[s.mobile, s.phone, s.email].filter(Boolean).join(" · ")}</div>
            {s.trn && <div className="small">TRN {s.trn}</div>}
          </div>
          <div style={{ textAlign: "right" }}>
            <div className="doc-title">{quote ? "Quotation" : inv.vatApplicable && inv.vat > 0 ? "Tax invoice" : "Invoice"}</div>
            <div><b>{inv.no}</b></div>
            <div>{fmtDate(inv.date)}</div>
            {inv.revision > 0 && <div className="small">{t("inv.revision", { n: inv.revision })}</div>}
            {old && <div><b>{t("inv.replaced")}</b></div>}
            {inv.dueDate && <div className="small">Due {fmtDate(inv.dueDate)}</div>}
          </div>
        </div>
        {s.invoiceHeader && <p style={{ whiteSpace: "pre-line" }}>{s.invoiceHeader}</p>}
        <p><span className="muted">Bill to</span><br /><b>{billTo?.name ?? (inv.walkIn || "Walk-in customer")}</b>
          {customer?.phone && <><br />{customer.phone}</>}{billTo?.vatTrn && <><br />TRN {billTo.vatTrn}</>}</p>
        <table>
          <thead><tr><th>#</th><th>Service</th><th className="r">Qty</th><th className="r">Govt fee</th><th className="r">Service charge</th><th className="r">Discount</th>{inv.vat > 0 && <th className="r">VAT</th>}<th className="r">Amount</th></tr></thead>
          <tbody>
            {inv.lines.map((l, i) => (
              <tr key={l.id ?? i} className={rejected.has(l.id ?? "") ? "struck" : ""}>
                <td>{i + 1}</td>
                <td>{l.description}{l.applicationNo && <div className="small muted">App. {l.applicationNo}</div>}{l.beneficiaryId && data.people[l.beneficiaryId] && <div className="small muted">{t("inv.for", { name: data.people[l.beneficiaryId] })}</div>}
                  {(l.dueDate || l.expiryDate) && <div className="small muted noprint">{[l.dueDate && t("inv.dueOn", { date: fmtDate(l.dueDate) }), l.expiryDate && t("inv.expiresOn", { date: fmtDate(l.expiryDate) })].filter(Boolean).join(" · ")}</div>}
                  {rejected.has(l.id ?? "") && <> <Badge text={t("inv.notCharged")} tone="red" /></>}</td>
                <td className="r">{l.qty}</td><td className="r"><Money v={l.qty * l.govFee} /></td><td className="r"><Money v={l.qty * l.serviceFee} /></td>
                <td className="r">{l.discount ? <Money v={l.discount} /> : ""}</td>
                {inv.vat > 0 && <td className="r"><Money v={l.vat} /></td>}
                <td className="r"><Money v={lineTotal(l)} /></td>
              </tr>
            ))}
          </tbody>
        </table>
        <table className="totals">
          <tbody>
            <tr><td>Service charge</td><td className="r"><Money v={inv.serviceSubtotal} /></td></tr>
            {inv.discountTotal > 0 && <tr><td>Discount</td><td className="r">−<Money v={inv.discountTotal} /></td></tr>}
            {inv.vat > 0 && <tr><td>VAT {inv.vatRate}%</td><td className="r"><Money v={inv.vat} /></td></tr>}
            <tr><td>Government fees</td><td className="r"><Money v={inv.govSubtotal} /></td></tr>
            <tr className="grand"><td>Total</td><td className="r"><Money v={inv.total} /></td></tr>
            {rejectedTotal !== 0 && <tr><td>{t("inv.rejectedTotal")}</td><td className="r">−<Money v={rejectedTotal} /></td></tr>}
            {custCardGov > 0 && <tr><td>Govt fee paid with customer's own card</td><td className="r">−<Money v={custCardGov} /></td></tr>}
            {state && <>
              {(custCardGov > 0 || rejectedTotal !== 0) && <tr><td><b>Customer pays us</b></td><td className="r"><b><Money v={state.total} /></b></td></tr>}
              <tr><td>Paid</td><td className="r"><Money v={state.paid} /></td></tr>
              <tr className="grand"><td>Balance due</td><td className="r"><Money v={state.outstanding} /></td></tr>
            </>}
          </tbody>
        </table>
        {inv.note && <p style={{ whiteSpace: "pre-line" }}>{inv.note}</p>}
        {(quote ? s.quotationTerms : s.invoiceTerms) && <p className="small" style={{ whiteSpace: "pre-line" }}>{quote ? s.quotationTerms : s.invoiceTerms}</p>}
        {s.iban && !quote && <p className="small">Bank: {s.bankName} · A/c {s.bankAccount} · IBAN {s.iban}</p>}
        {s.invoiceFooter && <p className="small muted" style={{ textAlign: "center" }}>{s.invoiceFooter}</p>}
      </div>

      {!quote && !voided && !old && (
        <div className="cols2 noprint" style={{ marginTop: 14 }}>
          <Card title="Payments">
            <Table rows={data.payments} empty="No payments yet." cols={[
              { h: "No", c: (p) => <a href={`#/receipt/${p.id}`}>{p.no}</a> }, { h: "Date", c: (p) => <D v={p.date} /> }, { h: "Into", c: (p) => p.into },
              { h: "Applied here", r: true, c: (p) => <Money v={p.allocated} /> },
            ]} />
            {state && state.outstanding > 0.005 && inv.customerId && (
              <form className="row" style={{ marginTop: 10 }} onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post(`/invoices/${id}/payments`, { amount: payAmt, into: payInto }), "Payment saved.")) { setPayAmt(0); reload(); } }}>
                <input type="number" step="0.01" min="0.01" required placeholder={money(state.outstanding)} value={payAmt || ""} onChange={(e) => setPayAmt(num(e.target.value))} style={{ width: 130 }} />
                <select aria-label={t("ui.payInto")} required value={payInto} onChange={(e) => setPayInto(e.target.value)}><option value="">Into…</option>{debitBooks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
                <button className="btn sm">Take payment</button>
                <button type="button" className="lnk" onClick={() => setPayAmt(state.outstanding)}>Full</button>
              </form>
            )}
          </Card>
          <Card title="Work on this invoice" actions={<a href={`#/work?show=all&invoice=${id}`}>Open work items</a>}>
            <Table rows={data.records} cols={[
              { h: "Service", c: (r) => r.application },
              { h: "Agent", c: (r) => nameIn(lk.agents, r.agentId) || <span className="muted">—</span> },
              { h: "Paid from", c: (r) => nameIn(lk.cashBooks, r.cashBookId) || <span className="muted">—</span> },
              { h: "Status", c: (r) => r.workStatus === "completed" ? <Badge text="Done" tone="green" /> : <Badge text="Pending" tone="amber" /> },
              ...(can(...FINANCE) ? [{ h: "Profit", r: true, c: (r: RecordRow) => <Money v={r.profit ?? 0} /> }] : []),
            ]} />
          </Card>
        </div>
      )}
      {!old && data.versions.length > 0 && <Card className="noprint" title={t("inv.versions")}>
        <Table rows={data.versions} rowKey={(x) => x.id} cols={[
          { h: t("inv.version"), c: (x) => <a href={`#/invoices/${id}?version=${x.id}`}>{x.revision === 0 ? t("inv.firstIssue") : t("inv.revision", { n: x.revision })}</a> },
          { h: t("inv.replacedOn"), c: (x) => fmtDT(x.createdAt) }, { h: t("hist.who"), c: (x) => x.savedByName }, { h: t("set.reason"), c: (x) => x.reason },
        ]} />
      </Card>}
    </Page>
  );
}

// ---------------- automatic rules in the entry forms ----------------
export const ruled = (a: RuleAnswer) => ({ agentCommission: a.commission ?? 0, agentFee: a.agentFee ?? 0, cusDiscount: a.discount ?? 0 });
/** An invoice line keeps the price of its invoice, so only the agent's side counts there. */
export const differs = (a: RuleAnswer, v: { agentCommission: number; agentFee: number; cusDiscount?: number; serviceCharge?: number }) => {
  const x = ruled(a);
  return r2(v.agentCommission) !== x.agentCommission || r2(v.agentFee) !== x.agentFee || (v.cusDiscount !== undefined && r2(v.cusDiscount) !== x.cusDiscount)
    || (v.serviceCharge !== undefined && a.serviceCharge !== null && r2(v.serviceCharge) !== a.serviceCharge);
};

// ---------------- quick entry ----------------
export function QuickEntry() {
  const { can, has, role } = useAuth();
  const employees = useEmployees(has("documents"));
  const lk = useLookups();
  const init = () => ({
    date: todayStr(), customerId: "", newCustomer: "", staffId: "", application: "", applicationNo: "", amount: 0, serviceCharge: lk?.settings.defaultServiceCharge ?? 0,
    cusDiscount: 0, dueDate: "", expiryDate: "", vatApplicable: true, vatInclusive: lk?.settings.vatInclusive ?? false, byAgent: false, agentId: "", cashBookId: "",
    agentCommission: lk?.settings.defaultAgentCommission ?? 0, agentFee: lk?.settings.defaultAgentFee ?? 0, completeNow: true, paid: 0, paidInto: "", overrideReason: "", beneficiaryId: "",
  });
  const [v, setV] = useState(init);
  const [busy, setBusy] = useState(false);
  const auto = !!lk?.settings.autoRules;
  const pkg = lk?.packages.find((p) => p.name.toLowerCase() === v.application.trim().toLowerCase());
  const answer = useRuleAnswer(auto && !pkg, { service: v.application, amount: v.amount, date: v.date, agentId: v.byAgent ? v.agentId || null : null, customerId: v.customerId || null });
  useEffect(() => { if (answer && !answer.problem) setV((o) => ({ ...o, ...ruled(answer), serviceCharge: answer.serviceCharge ?? o.serviceCharge })); }, [answer]);
  useEffect(() => { if (lk) setV(init()); /* eslint-disable-next-line react-hooks/exhaustive-deps */ }, [!!lk]);
  if (!lk) return <Page title="Quick entry"><Loading /></Page>;
  const set = (patch: Partial<typeof v>) => setV({ ...v, ...patch });
  const rate = lk.settings.vatRate;
  const book = lk.cashBooks.find((c) => c.id === v.cashBookId);
  const cust = lk.customers.find((c) => c.id === v.customerId);
  const vatOn = v.vatApplicable && (cust ? cust.vatApplicable : true);
  const sc = v.vatInclusive && vatOn ? v.serviceCharge / (1 + rate / 100) : v.serviceCharge;
  const disc = v.vatInclusive && vatOn ? v.cusDiscount / (1 + rate / 100) : v.cusDiscount;
  const vat = vatOn ? r2((sc - disc) * rate / 100) : 0;
  const total = r2((book?.isCustomerCard ? 0 : v.amount) + sc - disc + vat);
  const profit = r2(v.agentCommission - disc - v.agentFee + sc);
  const locked = auto && (!can(...MANAGERS) || (!!pkg && !v.overrideReason.trim())); // the server refuses other values too

  const loss = pkg ? "" : lossText(sc, disc, v.byAgent ? v.agentCommission : 0, v.byAgent ? v.agentFee : 0);
  // the server refuses this too; said here, before anything is sent (GAP-010)
  const refused = !pkg && r2(sc) < r2(disc) ? t("quick.discount") : !pkg && [v.amount, v.serviceCharge, v.cusDiscount, v.agentCommission, v.agentFee].some((x) => x < 0) ? t("quick.negative") : "";
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (refused) return; // the reason is on the screen
    if (loss && (await ask({ title: t("quick.loss"), text: `This job ${loss}.`, ok: t("bulk.saveAnyway") })) === null) return;
    setBusy(true);
    try {
      const inv = await saveWithCredit(role, (creditReason) => api.post<Invoice>("/quick-entry", {
        ...v, customerId: v.customerId || null, newCustomer: v.newCustomer || null, staffId: v.staffId || null, agentId: v.byAgent ? v.agentId || null : null,
        cashBookId: v.cashBookId || null, dueDate: v.dueDate || null, expiryDate: v.expiryDate || null, paidInto: v.paidInto || null, vatApplicable: vatOn, beneficiaryId: v.beneficiaryId || null, creditReason,
      }));
      if (!inv) return;
      toastOk(`Saved ${inv.no} — total ${money(inv.total)}.`);
      if (v.newCustomer) invalidateLookups();
      setV({ ...init(), date: v.date, staffId: v.staffId });
    } catch (err) { toastErr(err); } finally { setBusy(false); }
  };

  return (
    <Page title="Quick entry" actions={<a className="btn2" href="#/bulk">{t("quick.toBulk")}</a>}>
      <form onSubmit={submit} className="entry">
        <Card>
          <div className="form g3">
            <Part>{t("quick.partWho")}</Part>
            <label><Must>Date</Must><input type="date" required value={v.date} onChange={(e) => set({ date: e.target.value })} /></label>
            <label>Customer
              <select value={v.customerId} onChange={(e) => set({ customerId: e.target.value, newCustomer: "", beneficiaryId: "" })}>
                <option value="">Walk-in / new customer</option>{live(lk.customers).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </label>
            {!v.customerId && <label>New customer name<input value={v.newCustomer} onChange={(e) => set({ newCustomer: e.target.value })} placeholder="Leave empty for walk-in" /></label>}
            <label>Staff<select value={v.staffId} onChange={(e) => set({ staffId: e.target.value })}><option value="">—</option>{lk.staff.filter((s) => s.status === "active").map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
            <label><Must>Service</Must><input required list="qe-services" value={v.application} onChange={(e) => set({ application: e.target.value })} /></label>
            <datalist id="qe-services">{serviceNames(lk, true).map((s) => <option key={s} value={s} />)}</datalist>
            <label>Application no<input value={v.applicationNo} onChange={(e) => set({ applicationNo: e.target.value })} /></label>

            <Part>{t("quick.partAmounts")}</Part>
            {!pkg && <>
              <label>Govt fee<input type="number" step="0.01" value={v.amount} onChange={(e) => set({ amount: num(e.target.value) })} /></label>
              <label>Service charge<input type="number" step="0.01" disabled={locked && !!answer && answer.serviceCharge !== null} value={v.serviceCharge} onChange={(e) => set({ serviceCharge: num(e.target.value) })} /></label>
              <label>Discount<input type="number" step="0.01" disabled={locked} value={v.cusDiscount} onChange={(e) => set({ cusDiscount: num(e.target.value) })} /></label>
            </>}
            {pkg && <div className="wide note">Package <b>{pkg.name}</b>: {pkg.steps.length} lines will be added ({pkg.steps.map((s) => s.description).join(", ")}).</div>}
            <label>Paid from (govt fee)
              <select value={v.cashBookId} onChange={(e) => set({ cashBookId: e.target.value })}>
                <option value="">—</option>{live(lk.cashBooks).map((c) => <option key={c.id} value={c.id}>{c.name}{c.isCustomerCard ? " (customer's card)" : c.isServiceAgentCard ? " (agent card)" : ""}</option>)}
              </select>
            </label>
            <label className="check"><input type="checkbox" checked={v.vatApplicable} onChange={(e) => set({ vatApplicable: e.target.checked })} /> VAT on service charge</label>
            {v.vatApplicable && <label className="check"><input type="checkbox" checked={v.vatInclusive} onChange={(e) => set({ vatInclusive: e.target.checked })} /> Amount includes VAT</label>}

            <Part>{t("quick.partWork")}</Part>
            {has("documents") && v.customerId && <label>{t("people.employee")}<EmployeeSelect label={t("people.employee")} employees={employees} lk={lk} customerId={v.customerId} value={v.beneficiaryId} onChange={(beneficiaryId) => set({ beneficiaryId })} /></label>}
            <label>Due date<input type="date" value={v.dueDate} onChange={(e) => set({ dueDate: e.target.value })} /></label>
            <label>Expiry date<input type="date" value={v.expiryDate} onChange={(e) => set({ expiryDate: e.target.value })} /></label>
            <label className="check"><input type="checkbox" checked={v.byAgent} onChange={(e) => set({ byAgent: e.target.checked })} /> Done through a service agent</label>
            {v.byAgent && <>
              <label><Must>Agent</Must><select required value={v.agentId} onChange={(e) => set({ agentId: e.target.value })}><option value="">Choose…</option>{live(lk.agents, v.agentId).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select></label>
              <label>Agent commission (to us)<input type="number" step="0.01" disabled={locked} value={v.agentCommission} onChange={(e) => set({ agentCommission: num(e.target.value) })} /></label>
              <label>Agent fee (we pay)<input type="number" step="0.01" disabled={locked} value={v.agentFee} onChange={(e) => set({ agentFee: num(e.target.value) })} /></label>
            </>}
            <label className="check"><input type="checkbox" checked={v.completeNow} onChange={(e) => set({ completeNow: e.target.checked })} /> Work is completed</label>
            <RuleNote answer={answer} differs={!!answer && differs(answer, v)} reason={v.overrideReason} setReason={(overrideReason) => set({ overrideReason })} />
            {auto && pkg && <div className="wide small muted">{t("rule.package")}{can(...MANAGERS) && <label>{t("rule.packageReason")}<input value={v.overrideReason} onChange={(e) => set({ overrideReason: e.target.value })} /></label>}</div>}
          </div>
        </Card>
        <aside>
          <Card title={t("quick.partTotal")}>
            {!pkg && <table className="sums"><tbody>
              {!book?.isCustomerCard && <tr><td>{t("bulk.amount")}</td><td className="r"><Money v={v.amount} /></td></tr>}
              <tr><td>{t("pool.serviceCharge")}</td><td className="r"><Money v={sc} /></td></tr>
              {disc !== 0 && <tr><td>{t("bulk.cusDiscount")}</td><td className="r">−<Money v={disc} /></td></tr>}
              {vatOn && <tr><td>VAT {rate}%</td><td className="r"><Money v={vat} /></td></tr>}
              <tr className="grand"><td>Customer total</td><td className="r"><Money v={total} /></td></tr>
              {book?.isCustomerCard && <tr><td colSpan={2} className="small muted">Govt fee paid with customer's card</td></tr>}
              {can(...FINANCE) && <tr><td>Our profit</td><td className="r"><Money v={profit} /></td></tr>}
            </tbody></table>}
            <div className="form g1">
              {loss && !pkg && <div className="note neg">⚠ This job {loss}</div>}
              <label>Paid now<input type="number" step="0.01" min="0" value={v.paid} onChange={(e) => set({ paid: num(e.target.value) })} /></label>
              {v.paid > 0 && <label><Must>Paid into</Must><select required value={v.paidInto} onChange={(e) => set({ paidInto: e.target.value })}><option value="">Choose…</option>{lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>}
              <CreditNote customerId={v.customerId} extra={pkg ? sum(pkg.steps, (x) => (book?.isCustomerCard ? 0 : x.govFee) + x.serviceCharge * (1 + (vatOn ? rate / 100 : 0))) : total} />
              {refused && <div className="wide err-box" role="alert">{refused}</div>}
              <div className="wide row"><button className="btn" disabled={busy || !!refused}>{busy ? "Saving…" : "Save"}</button>{!pkg && <button type="button" className="lnk" onClick={() => set({ paid: total })}>Paid in full</button>}</div>
            </div>
          </Card>
        </aside>
      </form>
    </Page>
  );
}

// ---------------- work items ----------------
export function WorkItems() {
  const lk = useLookups();
  const { query } = useRoute();
  const { can } = useAuth();
  const show = query.get("show") ?? "pending";
  const q = query.get("q") ?? "";
  const invoice = query.get("invoice");
  const customer = query.get("customer") ?? "", expiry = query.get("expiry") ?? "", days = query.get("days") ?? "";
  const { data, error, reload } = useApi<RecordRow[]>(`/work-items${qs({ show, q, customer, expiry, days })}`);
  const rows = invoice ? data?.filter((r) => r.invoiceId === invoice) : data;
  return (
    <Page title="Work items">
      <Tabs value={show} onChange={(v) => setQuery({ show: v })} tabs={[["pending", "Pending"], ["overdue", "Overdue"], ["completed", "Completed"], ["all", "All"]]} />
      <Card>
        <div className="row filters"><input key={q} type="search" aria-label={t("search.button")} title={t("ui.enterSearch")} placeholder="Search service, app. no, customer" defaultValue={q} onKeyDown={(e) => e.key === "Enter" && setQuery({ q: (e.target as HTMLInputElement).value })} />
          <select aria-label={t("pool.customers")} value={customer} onChange={(e) => setQuery({ customer: e.target.value })}><option value="">{t("pool.customers")}</option>{lk?.customers.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
          <select aria-label={t("work.expiry")} value={expiry} onChange={(e) => setQuery({ expiry: e.target.value })}><option value="">{t("work.anyExpiry")}</option><option value="expired">{t("work.expired")}</option><option value="soon">{t("work.soon")}</option><option value="none">{t("work.noExpiry")}</option></select>
          {expiry === "soon" && <label>{t("work.days")}<input key={days} type="number" min="0" max="3650" style={{ width: 80 }} defaultValue={days || lk?.settings.expiryWarningDays} onKeyDown={(e) => e.key === "Enter" && setQuery({ days: (e.target as HTMLInputElement).value })} onBlur={(e) => e.target.value !== (days || String(lk?.settings.expiryWarningDays)) && setQuery({ days: e.target.value })} /></label>}
          <ClearFilters keys={["q", "customer", "expiry", "days", "invoice"]} />
        </div>
        {data && data.length >= 500 && <p className="note">{t("work.first500")}</p>}
        {error && <ErrorBox error={error} />}
        {lk && <Table className="work" rows={rows} rowKey={(r) => r.id} cols={[
          { h: "Invoice", c: (r) => <>{can(...OFFICE) ? <a className="nowrap ref" href={`#/invoices/${r.invoiceId}`}>{r.txnNo}</a> : <b className="nowrap">{r.txnNo}</b>}<div className="small muted"><D v={r.date} /></div></> },
          { h: "Customer", c: (r) => nameIn(lk.customers, r.customerId) },
          { h: "Service", c: (r) => <>{r.application}{r.applicationNo && <div className="small muted">{r.applicationNo}</div>}</> },
          { h: t("work.expiry"), c: (r) => { const n = daysUntil(r.expiryDate); return n === null ? "" : <><D v={r.expiryDate} /><div className={"small nowrap " + (n < 0 ? "neg" : "muted")}>{t(n < 0 ? "work.expiredAgo" : "work.left", { n: Math.abs(n) })}</div></>; } },
          ...(rows?.some((r) => r.staffId) ? [{ h: t("work.assigned"), c: (r: RecordRow) => nameIn(lk.staff, r.staffId) }] : []),
          { h: t("work.state"), c: (r) => { const late = r.workStatus !== "completed" && !!r.dueDate && r.dueDate < todayStr(); return <>
            {r.workStatus === "completed" ? <Badge text={t("work.finished")} tone="green" /> : late ? <Badge text={t("work.overdue")} tone="red" /> : <Badge text={t("work.open")} tone="amber" />}
            {r.dueDate && <div className={"small due" + (late ? " neg" : "")}><D v={r.dueDate} /></div>}</>; } },
          { h: "Done by / paid from", c: (r) => <WorkRow r={r} onSaved={reload} /> },
        ]} />}
      </Card>
    </Page>
  );
}

function WorkRow({ r, onSaved }: { r: RecordRow; onSaved: () => void }) {
  const lk = useLookups()!;
  const [v, setV] = useState({ agentId: r.agentId ?? "", cashBookId: r.cashBookId ?? "", agentCommission: r.agentCommission, agentFee: r.agentFee });
  const [overrideReason, setReason] = useState("");
  const { can, role } = useAuth();
  const auto = lk.settings.autoRules;
  // a saved entry keeps its values; the rules are asked when another agent is chosen
  const other = v.agentId !== (r.agentId ?? "");
  const answer = useRuleAnswer(auto && (other || v.agentCommission !== r.agentCommission || v.agentFee !== r.agentFee), { service: r.application, amount: r.amount, date: r.date, agentId: v.agentId || null, customerId: r.customerId });
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { if (answer && !answer.problem && other) setV((o) => ({ ...o, agentCommission: answer.commission ?? 0, agentFee: answer.agentFee ?? 0 })); }, [answer]);
  const pick = (agentId: string) => setV(agentId === (r.agentId ?? "") ? { ...v, agentId, agentCommission: r.agentCommission, agentFee: r.agentFee } : { ...v, agentId });
  const locked = auto && !can(...MANAGERS);
  const save = async (action: string) => {
    const saved = await saveWithCredit(role, (creditReason) => api.post<object>(`/work-items/${r.id}`, { ...v, agentId: v.agentId || null, cashBookId: v.cashBookId || null, overrideReason, creditReason, action, version: r.rowVersion }));
    if (saved) toastOk(action === "complete" ? "Marked as done." : action === "reopen" ? "Reopened." : "Saved.");
    onSaved();
  };
  return (
    <div className="work-do">
      <select aria-label={t("pool.agent")} value={v.agentId} onChange={(e) => pick(e.target.value)}><option value="">In-house</option>{live(lk.agents, v.agentId).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select>
      <select aria-label={t("bulk.cashBookId")} value={v.cashBookId} onChange={(e) => setV({ ...v, cashBookId: e.target.value })}><option value="">Paid from…</option>{live(lk.cashBooks, v.cashBookId).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
      {v.agentId && <>
        <input type="number" step="0.01" title="Agent commission" aria-label={t("pool.commission")} disabled={locked} value={v.agentCommission} onChange={(e) => setV({ ...v, agentCommission: num(e.target.value) })} />
        <input type="number" step="0.01" title="Agent fee" aria-label={t("bulk.agentFee")} disabled={locked} value={v.agentFee} onChange={(e) => setV({ ...v, agentFee: num(e.target.value) })} />
      </>}
      <button className="btn2 sm" onClick={() => save("save")}>Save</button>
      {r.workStatus === "completed"
        ? <><Badge text={`Done ${fmtDate(r.completedOn)}`} tone="green" /><button className="lnk" onClick={() => save("reopen")}>Reopen</button></>
        : <button className="btn sm" onClick={() => save("complete")}>Done</button>}
      <RuleNote answer={answer} differs={!!answer && differs(answer, { agentCommission: v.agentCommission, agentFee: v.agentFee })} reason={overrideReason} setReason={setReason} />
    </div>
  );
}
