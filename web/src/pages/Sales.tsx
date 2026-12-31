import { useEffect, useMemo, useState, type FormEvent } from "react";
import { api, download, qs } from "../api";
import { t } from "../i18n";
import { FINANCE, MANAGERS, act, fmtDate, go, invalidateLookups, live, lossText, money, nameIn, num, r2, serviceNames, setQuery, todayStr, toastErr, toastOk, useApi, useAuth, useLookups, useRoute, waLink, type Lookups, type Settings } from "../lib";
import { Badge, Card, ConfirmButton, D, ErrorBox, Loading, Money, Page, RangeFilter, Table, Tabs, sum, useRange } from "../ui";
import { OFFICE } from "../nav";
import { RuleNote, askRules, useRuleAnswer, type RuleAnswer } from "./Rules";

// ---------------- types ----------------
export interface RecordRow {
  id: string; kind: string; txnNo: string; date: string; customerId: string | null; staffId: string | null; application: string; applicationNo: string;
  amount: number; cashBookId: string | null; agentId: string | null; cusDiscount: number; serviceCharge: number; vatAmount: number;
  agentCommission: number; agentFee: number; status: string; rejectReason: string; invoiceId: string | null; workStatus: string | null;
  completedOn: string | null; dueDate: string | null; expiryDate: string | null; custTotal: number; profit: number | null; recognizedProfit: number | null;
  customerCard: boolean; agentCard: boolean; ruleSnapshot: string | null; beneficiaryId: string | null; representativeId: string | null; rowVersion: number;
}
interface Line { id?: string; description: string; applicationNo: string; qty: number; govFee: number; serviceFee: number; discount: number; vat?: number; expiryDate: string | null; dueDate: string | null }
interface Invoice {
  id: string; kind: string; no: string; status: string; date: string; customerId: string | null; walkIn: string; staffId: string | null; vatApplicable: boolean;
  vatInclusive: boolean; vatRate: number; note: string; dueDate: string | null; serviceSubtotal: number; govSubtotal: number; discountTotal: number; vat: number;
  total: number; lines: Line[]; fromQuoteId: string | null; convertedToId: string | null; enquiryId: string | null; rowVersion: number;
}
interface InvoiceDetail {
  invoice: Invoice; state: { total: number; paid: number; outstanding: number } | null;
  customer: { id: string; name: string; phone: string; address: string; vatTrn: string; email: string } | null;
  /** as they were when the document was made */
  billTo: { name: string; vatTrn: string; address: string } | null;
  records: RecordRow[]; payments: { id: string; no: string; date: string; amount: number; into: string; allocated: number }[]; settings: Settings;
}
const statusTone = (s: string) => (s === "Paid" || s === "Converted" ? "green" : s === "Cancelled" ? "grey" : s === "Part paid" ? "blue" : "amber") as "green";

// ---------------- invoice list ----------------
export function InvoiceList({ kind }: { kind: string }) {
  const { query } = useRoute();
  const { from, to } = useRange(todayStr().slice(0, 5) + "01-01");
  const status = query.get("status") ?? "";
  const q = query.get("q") ?? "";
  const { data, error } = useApi<{ id: string; no: string; date: string; customer: string; total: number; label: string; paid: number; outstanding: number; workDone: number; lines: number }[]>(
    `/invoices${qs({ kind, from, to, status, q })}`);
  const quote = kind === "quotation";
  return (
    <Page title={quote ? "Quotations" : "Invoices"} actions={<a className="btn" href={`#/invoices/new?kind=${kind}`}>New {quote ? "quotation" : "invoice"}</a>}>
      <Card>
        <RangeFilter from={from} to={to}>
          <select value={status} onChange={(e) => setQuery({ status: e.target.value })}>
            <option value="">All</option>
            {(quote ? ["Draft", "Converted", "Cancelled"] : ["Unpaid", "Part paid", "Paid", "Cancelled"]).map((s) => <option key={s}>{s}</option>)}
          </select>
          <input placeholder="Search no. or customer" defaultValue={q} onKeyDown={(e) => e.key === "Enter" && setQuery({ q: (e.target as HTMLInputElement).value })} />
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
          { h: "Status", c: (r) => <Badge text={r.label} tone={statusTone(r.label)} /> },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- invoice form ----------------
const blankLine = (): Line => ({ description: "", applicationNo: "", qty: 1, govFee: 0, serviceFee: 0, discount: 0, expiryDate: null, dueDate: null });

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
  const [overrideReason, setReason] = useState("");
  const { can } = useAuth();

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
      lines: lines.map((l) => ({ ...l, qty: Number(l.qty) || 1, expiryDate: l.expiryDate || null, dueDate: l.dueDate || null })), paid, paidInto: paidInto || null, version: existing.data?.invoice.rowVersion, overrideReason: overrideReason || null,
    };
    try {
      const inv = id ? await api.put<Invoice>(`/invoices/${id}`, body) : await api.post<Invoice>("/invoices", body);
      invalidateLookups();
      go(`/invoices/${inv.id}`);
    } catch (err) { toastErr(err); } finally { setBusy(false); }
  };

  if (!lk || (id && !existing.data)) return <Page title="Invoice">{existing.error ? <ErrorBox error={existing.error} /> : <Loading />}</Page>;
  const debitBooks = lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);
  return (
    <Page title={id ? `Edit ${existing.data?.invoice.no}` : kind === "quotation" ? "New quotation" : "New invoice"}>
      <form onSubmit={submit}>
        <Card>
          <div className="form g4">
            <label>Date<input type="date" required value={head.date} onChange={(e) => setHead({ ...head, date: e.target.value })} /></label>
            <label>Customer
              <select value={head.customerId} onChange={(e) => setHead({ ...head, customerId: e.target.value })}>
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
            {customer && !customer.vatApplicable && <div className="muted small">This customer is set as no-VAT.</div>}
          </div>
        </Card>
        <Card title="Services" actions={lk.packages.length > 0 && (
          <select value="" onChange={(e) => addPackage(e.target.value)}><option value="">+ Add a package…</option>{lk.packages.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select>
        )}>
          <div className="table-wrap">
            <table className="lines">
              <thead><tr><th>Service</th><th>Application no</th><th>Qty</th><th className="r">Govt fee</th><th className="r">Service charge</th><th className="r">Discount</th><th>Expiry</th><th></th></tr></thead>
              <tbody>
                {lines.map((l, i) => (
                  <tr key={i}>
                    <td className="w-desc"><input list="services" value={l.description} onChange={(e) => setLine(i, { description: e.target.value })} onBlur={() => { if (l.description !== existing.data?.invoice.lines.find((x) => x.id === l.id)?.description) void byRule(i); }} placeholder="e.g. Visa renewal" /></td>
                    <td><input value={l.applicationNo} onChange={(e) => setLine(i, { applicationNo: e.target.value })} /></td>
                    <td style={{ width: 70 }}><input type="number" min="1" step="1" value={l.qty} onChange={(e) => setLine(i, { qty: num(e.target.value) })} /></td>
                    <td className="w-num"><input type="number" step="0.01" value={l.govFee} onChange={(e) => setLine(i, { govFee: num(e.target.value) })} /></td>
                    <td className="w-num"><input type="number" step="0.01" value={l.serviceFee} onChange={(e) => setLine(i, { serviceFee: num(e.target.value) })} /></td>
                    <td className="w-num"><input type="number" step="0.01" value={l.discount} onChange={(e) => setLine(i, { discount: num(e.target.value) })} /></td>
                    <td style={{ width: 150 }}><input type="date" value={l.expiryDate ?? ""} onChange={(e) => setLine(i, { expiryDate: e.target.value || null })} /></td>
                    <td><button type="button" className="lnk red" onClick={() => setLines(lines.length > 1 ? lines.filter((_, j) => j !== i) : [blankLine()])}>✕</button></td>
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
        <Card>
          <div className="form g3">
            <label className="wide">Note<textarea rows={2} value={head.note} onChange={(e) => setHead({ ...head, note: e.target.value })} /></label>
            {!id && kind === "invoice" && <>
              <label>Paid now<input type="number" step="0.01" min="0" value={paid} onChange={(e) => setPaid(num(e.target.value))} /></label>
              {paid > 0 && <label>Paid into<select required value={paidInto} onChange={(e) => setPaidInto(e.target.value)}><option value="">Choose…</option>{debitBooks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>}
            </>}
            {lk.settings.autoRules && can(...MANAGERS) && <label className="wide">{t("rule.invoiceReason")}<input maxLength={300} value={overrideReason} onChange={(e) => setReason(e.target.value)} /></label>}
            <div className="wide row">
              <button className="btn" disabled={busy}>{busy ? "Saving…" : id ? "Save changes" : kind === "quotation" ? "Save quotation" : "Save invoice"}</button>
              <button type="button" className="btn2" onClick={() => history.back()}>Cancel</button>
            </div>
          </div>
        </Card>
      </form>
    </Page>
  );
}

// ---------------- invoice view / print ----------------
export function InvoiceView({ id }: { id: string }) {
  const { can } = useAuth();
  const lk = useLookups();
  const { data, error, reload } = useApi<InvoiceDetail>(`/invoices/${id}`);
  const [payAmt, setPayAmt] = useState(0);
  const [payInto, setPayInto] = useState("");
  if (error) return <Page title="Invoice"><ErrorBox error={error} /></Page>;
  if (!data || !lk) return <Page title="Invoice"><Loading /></Page>;
  const { invoice: inv, state, customer, billTo, settings: s } = data;
  const quote = inv.kind === "quotation";
  const voided = inv.status === "void";
  const custCardGov = data.records.filter((r) => r.customerCard).reduce((a, r) => a + r.amount, 0);
  const debitBooks = lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);

  return (
    <Page title={`${quote ? "Quotation" : "Invoice"} ${inv.no}`} actions={<>
      {!voided && inv.status !== "converted" && <a className="btn2" href={`#/invoices/${id}/edit`}>Edit</a>}
      {quote && inv.status === "draft" && <button className="btn" onClick={async () => { try { const n = await api.post<Invoice>(`/invoices/${id}/convert`); go(`/invoices/${n.id}`); } catch (e) { toastErr(e); } }}>Convert to invoice</button>}
      <button className="btn2" onClick={() => window.print()}>Print / PDF</button>
      {customer?.phone && !voided && <a className="btn2" target="_blank" rel="noreferrer" href={waLink(customer.phone,
        quote
          ? `Dear ${customer.name}, here is our quotation ${inv.no} from ${s.businessName}: ${s.currency} ${money(state?.total ?? 0)}. Please let us know to go ahead. Thank you.`
          : `Dear ${customer.name}, invoice ${inv.no} from ${s.businessName}: ${s.currency} ${money(state?.total ?? 0)}${state && state.outstanding > 0.005 ? `, balance due ${s.currency} ${money(state.outstanding)}` : ", fully paid"}. Thank you.`)}>WhatsApp</a>}
      {!voided && can(...MANAGERS) && <ConfirmButton label="Cancel" className="btn2" confirm={`Cancel ${inv.no}? Its lines leave the accounts.`} onClick={() => act(() => api.post(`/invoices/${id}/void`), "Cancelled.").then(reload)} />}
    </>}>
      {voided && <div className="err-box">This {quote ? "quotation" : "invoice"} is cancelled.</div>}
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
              <tr key={l.id ?? i}>
                <td>{i + 1}</td>
                <td>{l.description}{l.applicationNo && <div className="small muted">App. {l.applicationNo}</div>}</td>
                <td className="r">{l.qty}</td><td className="r"><Money v={l.qty * l.govFee} /></td><td className="r"><Money v={l.qty * l.serviceFee} /></td>
                <td className="r">{l.discount ? <Money v={l.discount} /> : ""}</td>
                {inv.vat > 0 && <td className="r"><Money v={l.vat} /></td>}
                <td className="r"><Money v={l.qty * (l.govFee + l.serviceFee) - l.discount + (l.vat ?? 0)} /></td>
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
            {custCardGov > 0 && <tr><td>Govt fee paid with customer's own card</td><td className="r">−<Money v={custCardGov} /></td></tr>}
            {state && <>
              {custCardGov > 0 && <tr><td><b>Customer pays us</b></td><td className="r"><b><Money v={state.total} /></b></td></tr>}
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

      {!quote && !voided && (
        <div className="cols2 noprint" style={{ marginTop: 14 }}>
          <Card title="Payments">
            <Table rows={data.payments} empty="No payments yet." cols={[
              { h: "No", c: (p) => <a href={`#/receipt/${p.id}`}>{p.no}</a> }, { h: "Date", c: (p) => <D v={p.date} /> }, { h: "Into", c: (p) => p.into },
              { h: "Applied here", r: true, c: (p) => <Money v={p.allocated} /> },
            ]} />
            {state && state.outstanding > 0.005 && inv.customerId && (
              <form className="row" style={{ marginTop: 10 }} onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post(`/invoices/${id}/payments`, { amount: payAmt, into: payInto }), "Payment saved.")) { setPayAmt(0); reload(); } }}>
                <input type="number" step="0.01" min="0.01" required placeholder={money(state.outstanding)} value={payAmt || ""} onChange={(e) => setPayAmt(num(e.target.value))} style={{ width: 130 }} />
                <select required value={payInto} onChange={(e) => setPayInto(e.target.value)}><option value="">Into…</option>{debitBooks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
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
    </Page>
  );
}

// ---------------- automatic rules in the entry forms ----------------
const ruled = (a: RuleAnswer) => ({ agentCommission: a.commission ?? 0, agentFee: a.agentFee ?? 0, cusDiscount: a.discount ?? 0 });
/** An invoice line keeps the price of its invoice, so only the agent's side counts there. */
const differs = (a: RuleAnswer, v: { agentCommission: number; agentFee: number; cusDiscount?: number; serviceCharge?: number }) => {
  const x = ruled(a);
  return r2(v.agentCommission) !== x.agentCommission || r2(v.agentFee) !== x.agentFee || (v.cusDiscount !== undefined && r2(v.cusDiscount) !== x.cusDiscount)
    || (v.serviceCharge !== undefined && a.serviceCharge !== null && r2(v.serviceCharge) !== a.serviceCharge);
};

// ---------------- quick entry ----------------
export function QuickEntry() {
  const { can } = useAuth();
  const lk = useLookups();
  const init = () => ({
    date: todayStr(), customerId: "", newCustomer: "", staffId: "", application: "", applicationNo: "", amount: 0, serviceCharge: lk?.settings.defaultServiceCharge ?? 0,
    cusDiscount: 0, dueDate: "", expiryDate: "", vatApplicable: true, vatInclusive: lk?.settings.vatInclusive ?? false, byAgent: false, agentId: "", cashBookId: "",
    agentCommission: lk?.settings.defaultAgentCommission ?? 0, agentFee: lk?.settings.defaultAgentFee ?? 0, completeNow: true, paid: 0, paidInto: "", overrideReason: "",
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
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (loss && !confirm(`This job ${loss}.\n\nSave anyway?`)) return;
    setBusy(true);
    try {
      const inv = await api.post<Invoice>("/quick-entry", {
        ...v, customerId: v.customerId || null, newCustomer: v.newCustomer || null, staffId: v.staffId || null, agentId: v.byAgent ? v.agentId || null : null,
        cashBookId: v.cashBookId || null, dueDate: v.dueDate || null, expiryDate: v.expiryDate || null, paidInto: v.paidInto || null, vatApplicable: vatOn,
      });
      toastOk(`Saved ${inv.no} — total ${money(inv.total)}.`);
      if (v.newCustomer) invalidateLookups();
      setV({ ...init(), date: v.date, staffId: v.staffId });
    } catch (err) { toastErr(err); } finally { setBusy(false); }
  };

  return (
    <Page title="Quick entry">
      <form onSubmit={submit}>
        <Card>
          <div className="form g4">
            <label>Date<input type="date" required value={v.date} onChange={(e) => set({ date: e.target.value })} /></label>
            <label>Customer
              <select value={v.customerId} onChange={(e) => set({ customerId: e.target.value, newCustomer: "" })}>
                <option value="">Walk-in / new customer</option>{live(lk.customers).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </label>
            {!v.customerId && <label>New customer name<input value={v.newCustomer} onChange={(e) => set({ newCustomer: e.target.value })} placeholder="Leave empty for walk-in" /></label>}
            <label>Staff<select value={v.staffId} onChange={(e) => set({ staffId: e.target.value })}><option value="">—</option>{lk.staff.filter((s) => s.status === "active").map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
            <label>Service<input required list="qe-services" value={v.application} onChange={(e) => set({ application: e.target.value })} /></label>
            <datalist id="qe-services">{serviceNames(lk, true).map((s) => <option key={s} value={s} />)}</datalist>
            <label>Application no<input value={v.applicationNo} onChange={(e) => set({ applicationNo: e.target.value })} /></label>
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
            <label>Due date<input type="date" value={v.dueDate} onChange={(e) => set({ dueDate: e.target.value })} /></label>
            <label>Expiry date<input type="date" value={v.expiryDate} onChange={(e) => set({ expiryDate: e.target.value })} /></label>
            <label className="check"><input type="checkbox" checked={v.vatApplicable} onChange={(e) => set({ vatApplicable: e.target.checked })} /> VAT on service charge</label>
            {v.vatApplicable && <label className="check"><input type="checkbox" checked={v.vatInclusive} onChange={(e) => set({ vatInclusive: e.target.checked })} /> Amount includes VAT</label>}
            <label className="check"><input type="checkbox" checked={v.byAgent} onChange={(e) => set({ byAgent: e.target.checked })} /> Done through a service agent</label>
            {v.byAgent && <>
              <label>Agent<select required value={v.agentId} onChange={(e) => set({ agentId: e.target.value })}><option value="">Choose…</option>{live(lk.agents, v.agentId).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select></label>
              <label>Agent commission (to us)<input type="number" step="0.01" disabled={locked} value={v.agentCommission} onChange={(e) => set({ agentCommission: num(e.target.value) })} /></label>
              <label>Agent fee (we pay)<input type="number" step="0.01" disabled={locked} value={v.agentFee} onChange={(e) => set({ agentFee: num(e.target.value) })} /></label>
            </>}
            <label className="check"><input type="checkbox" checked={v.completeNow} onChange={(e) => set({ completeNow: e.target.checked })} /> Work is completed</label>
            <RuleNote answer={answer} differs={!!answer && differs(answer, v)} reason={v.overrideReason} setReason={(overrideReason) => set({ overrideReason })} />
            {auto && pkg && <div className="wide small muted">{t("rule.package")}{can(...MANAGERS) && <label>{t("rule.packageReason")}<input value={v.overrideReason} onChange={(e) => set({ overrideReason: e.target.value })} /></label>}</div>}
          </div>
        </Card>
        <Card>
          <div className="form g4">
            {!pkg && <div><div className="muted small">Customer total</div><div className="stat-value">{money(total)}</div>{book?.isCustomerCard && <div className="small muted">Govt fee paid with customer's card</div>}</div>}
            {!pkg && <div>{can(...FINANCE) && <><div className="muted small">Our profit</div><div className="stat-value">{money(profit)}</div></>}{loss && <div className="small" style={{ color: "var(--red)" }}>⚠ This job {loss}</div>}</div>}
            <label>Paid now<input type="number" step="0.01" min="0" value={v.paid} onChange={(e) => set({ paid: num(e.target.value) })} /></label>
            {v.paid > 0 && <label>Paid into<select required value={v.paidInto} onChange={(e) => set({ paidInto: e.target.value })}><option value="">Choose…</option>{lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>}
            <div className="wide row"><button className="btn" disabled={busy}>{busy ? "Saving…" : "Save"}</button>{!pkg && <button type="button" className="lnk" onClick={() => set({ paid: total })}>Paid in full</button>}</div>
          </div>
        </Card>
      </form>
    </Page>
  );
}

// ---------------- bulk entry ----------------
interface BulkRow { date: string; customerId: string; application: string; applicationNo: string; amount: number; cashBookId: string; agentId: string; cusDiscount: number; serviceCharge: number; agentCommission: number; agentFee: number; staffId: string; vat: boolean }
/** Asks the rules for one row and fills it; shows only what went wrong. */
function BulkRule({ r, fill }: { r: BulkRow; fill: (p: Partial<BulkRow>) => void }) {
  const a = useRuleAnswer(true, { service: r.application, amount: r.amount, date: r.date, agentId: r.agentId || null, customerId: r.customerId || null });
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { if (a && !a.problem) fill({ ...ruled(a), serviceCharge: a.serviceCharge ?? r.serviceCharge }); }, [a]);
  return a?.problem ? <span className="neg small">{a.problem}</span> : a && differs(a, r) ? <Badge text={t("rule.changed")} tone="amber" /> : a ? <span className="small muted">{a.service}</span> : null;
}
export function BulkEntry() {
  const lk = useLookups();
  const { can } = useAuth();
  const [reason, setReason] = useState("");
  const blank = (date = todayStr()): BulkRow => ({ date, customerId: "", application: "", applicationNo: "", amount: 0, cashBookId: "", agentId: "", cusDiscount: 0, serviceCharge: 0, agentCommission: 0, agentFee: 0, staffId: "", vat: true });
  const [rows, setRows] = useState<BulkRow[]>(() => Array.from({ length: 8 }, () => blank()));
  if (!lk) return <Page title="Bulk entry"><Loading /></Page>;
  const auto = lk.settings.autoRules, locked = auto && !can(...MANAGERS);
  const set = (i: number, p: Partial<BulkRow>) => setRows((rs) => rs.map((r, j) => (j === i ? { ...r, ...p } : r)));
  const save = async () => {
    const filled = rows.filter((r) => r.application.trim() || r.amount || r.serviceCharge);
    const losers = filled.map((r, i) => { const t = lossText(r.serviceCharge, r.cusDiscount, r.agentCommission, r.agentFee); return t ? `Row ${i + 1} (${r.application || "job"}): ${t}` : ""; }).filter(Boolean);
    if (losers.length && !confirm(`${losers.length} job(s) lose money:\n${losers.slice(0, 8).join("\n")}\n\nSave anyway?`)) return;
    const body = filled.map((r) => ({ ...r, cashBookId: r.cashBookId || null, agentId: r.agentId || null, staffId: r.staffId || null, overrideReason: reason.trim() || null }));
    if (await act(() => api.post("/bulk-entry", body), `${filled.length} rows saved.`)) { setReason(""); setRows(Array.from({ length: 8 }, () => blank(rows[0].date))); }
  };
  const numCell = (i: number, k: keyof BulkRow) => <td className="w-num"><input type="number" step="0.01" disabled={locked && k !== "amount" && k !== "serviceCharge"} value={rows[i][k] as number} onChange={(e) => set(i, { [k]: num(e.target.value) } as Partial<BulkRow>)} /></td>;
  return (
    <Page title="Bulk entry" actions={<button className="btn" onClick={save}>Save all</button>}>
      <Card>
        <p className="muted small">For many quick services without an invoice (e.g. typing). Empty rows are skipped.</p>
        {auto && !locked && <label>{t("rule.bulkReason")}<input value={reason} onChange={(e) => setReason(e.target.value)} /></label>}
        <div className="table-wrap">
          <table className="lines">
            <thead><tr><th>Date</th><th>Customer</th><th>Service</th><th>App. no</th><th>Govt fee</th><th>Paid from</th><th>Agent</th><th>Service ch.</th><th>Discount</th><th>Comm.</th><th>Agent fee</th><th>Staff</th><th>VAT</th>{auto && <th>{t("rule.byRule")}</th>}</tr></thead>
            <tbody>
              {rows.map((r, i) => (
                <tr key={i}>
                  <td style={{ width: 140 }}><input type="date" value={r.date} onChange={(e) => set(i, { date: e.target.value })} /></td>
                  <td><select value={r.customerId} onChange={(e) => set(i, { customerId: e.target.value })}><option value="">—</option>{live(lk.customers, r.customerId).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></td>
                  <td className="w-desc"><input list="bulk-services" value={r.application} onChange={(e) => set(i, { application: e.target.value })} /></td>
                  <td><input value={r.applicationNo} onChange={(e) => set(i, { applicationNo: e.target.value })} /></td>
                  {numCell(i, "amount")}
                  <td><select value={r.cashBookId} onChange={(e) => set(i, { cashBookId: e.target.value })}><option value="">—</option>{live(lk.cashBooks, r.cashBookId).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></td>
                  <td><select value={r.agentId} onChange={(e) => set(i, { agentId: e.target.value })}><option value="">—</option>{live(lk.agents, r.agentId).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select></td>
                  {numCell(i, "serviceCharge")}{numCell(i, "cusDiscount")}{numCell(i, "agentCommission")}{numCell(i, "agentFee")}
                  <td><select value={r.staffId} onChange={(e) => set(i, { staffId: e.target.value })}><option value="">—</option>{live(lk.staff, r.staffId).map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></td>
                  <td><input type="checkbox" checked={r.vat} onChange={(e) => set(i, { vat: e.target.checked })} /></td>
                  {auto && <td><BulkRule r={r} fill={(p) => set(i, p)} /></td>}
                </tr>
              ))}
            </tbody>
          </table>
          <datalist id="bulk-services">{serviceNames(lk).map((s) => <option key={s} value={s} />)}</datalist>
        </div>
        <button className="btn2 sm" onClick={() => setRows([...rows, ...Array.from({ length: 5 }, () => blank(rows[0]?.date))])}>+ 5 rows</button>
      </Card>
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
  const { data, error, reload } = useApi<RecordRow[]>(`/work-items${qs({ show, q })}`);
  const rows = invoice ? data?.filter((r) => r.invoiceId === invoice) : data;
  return (
    <Page title="Work items">
      <Tabs value={show} onChange={(v) => setQuery({ show: v })} tabs={[["pending", "Pending"], ["overdue", "Overdue"], ["completed", "Completed"], ["all", "All"]]} />
      <Card>
        <div className="row filters"><input key={q} placeholder="Search service, app. no, customer" defaultValue={q} onKeyDown={(e) => e.key === "Enter" && setQuery({ q: (e.target as HTMLInputElement).value })} /></div>
        {error && <ErrorBox error={error} />}
        {lk && <Table rows={rows} rowKey={(r) => r.id} cols={[
          { h: "Invoice", c: (r) => can(...OFFICE) ? <a href={`#/invoices/${r.invoiceId}`}>{r.txnNo}</a> : r.txnNo },
          { h: "Date", c: (r) => <D v={r.date} /> },
          { h: "Customer", c: (r) => nameIn(lk.customers, r.customerId) },
          { h: "Service", c: (r) => <>{r.application}{r.applicationNo && <div className="small muted">{r.applicationNo}</div>}</> },
          { h: "Due", c: (r) => r.dueDate ? <span className={r.workStatus !== "completed" && r.dueDate < todayStr() ? "neg" : ""}>{fmtDate(r.dueDate)}</span> : "" },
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
  const { can } = useAuth();
  const auto = lk.settings.autoRules;
  // a saved entry keeps its values; the rules are asked when another agent is chosen
  const other = v.agentId !== (r.agentId ?? "");
  const answer = useRuleAnswer(auto && (other || v.agentCommission !== r.agentCommission || v.agentFee !== r.agentFee), { service: r.application, amount: r.amount, date: r.date, agentId: v.agentId || null, customerId: r.customerId });
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { if (answer && !answer.problem && other) setV((o) => ({ ...o, agentCommission: answer.commission ?? 0, agentFee: answer.agentFee ?? 0 })); }, [answer]);
  const pick = (agentId: string) => setV(agentId === (r.agentId ?? "") ? { ...v, agentId, agentCommission: r.agentCommission, agentFee: r.agentFee } : { ...v, agentId });
  const locked = auto && !can(...MANAGERS);
  const save = (action: string) => act(() => api.post(`/work-items/${r.id}`, { ...v, agentId: v.agentId || null, cashBookId: v.cashBookId || null, overrideReason, action, version: r.rowVersion }),
    action === "complete" ? "Marked as done." : action === "reopen" ? "Reopened." : "Saved.").then(onSaved);
  return (
    <div className="row">
      <select value={v.agentId} onChange={(e) => pick(e.target.value)}><option value="">In-house</option>{live(lk.agents, v.agentId).map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select>
      <select value={v.cashBookId} onChange={(e) => setV({ ...v, cashBookId: e.target.value })}><option value="">Paid from…</option>{live(lk.cashBooks, v.cashBookId).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
      {v.agentId && <>
        <input type="number" step="0.01" title="Agent commission" disabled={locked} style={{ width: 90 }} value={v.agentCommission} onChange={(e) => setV({ ...v, agentCommission: num(e.target.value) })} />
        <input type="number" step="0.01" title="Agent fee" disabled={locked} style={{ width: 90 }} value={v.agentFee} onChange={(e) => setV({ ...v, agentFee: num(e.target.value) })} />
      </>}
      <button className="btn2 sm" onClick={() => save("save")}>Save</button>
      {r.workStatus === "completed"
        ? <><Badge text={`Done ${fmtDate(r.completedOn)}`} tone="green" /><button className="lnk" onClick={() => save("reopen")}>Reopen</button></>
        : <button className="btn sm" onClick={() => save("complete")}>Done</button>}
      <RuleNote answer={answer} differs={!!answer && differs(answer, { agentCommission: v.agentCommission, agentFee: v.agentFee })} reason={overrideReason} setReason={setReason} />
    </div>
  );
}

// ---------------- data pool & approvals ----------------
export function DataPool() {
  const lk = useLookups();
  const { can } = useAuth();
  const { query } = useRoute();
  const { from, to } = useRange();
  const f = { customer: query.get("customer"), agent: query.get("agent"), staff: query.get("staff"), cashBook: query.get("cashBook"), status: query.get("status"), q: query.get("q") };
  const { data, error, reload } = useApi<RecordRow[]>(`/records${qs({ from, to, ...f })}`);
  const [edit, setEdit] = useState<RecordRow | null>(null);
  const mgr = can(...MANAGERS);
  // the same rule as the server: an approved entry is changed only by a role that can give that approval
  const mayChange = (r: RecordRow) => !lk?.settings.approvals || (r.status === "cfo_approved" ? can("owner", "cfo") : r.status !== "manager_approved" || mgr);
  const sel = (k: keyof typeof f, label: string, list: { id: string; name: string }[] | undefined) => (
    <select value={f[k] ?? ""} onChange={(e) => setQuery({ [k]: e.target.value })}><option value="">{label}</option>{(list ?? []).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select>
  );
  return (
    <Page title="Data pool" actions={<>
      <button className="btn2" onClick={() => download(`/records/export${qs({ from, to, ...f })}`).catch(toastErr)}>Export CSV</button>
      {mgr && f.status === "waiting" && <>
        <button className="btn2" onClick={() => act(() => api.post("/records/approve-all", { step: "manager" }), "Approved.").then(reload)}>Approve all (manager)</button>
        {can("owner", "cfo") && <button className="btn" onClick={() => act(() => api.post("/records/approve-all", { step: "final" }), "Approved.").then(reload)}>Final approve all</button>}
      </>}
    </>}>
      <Card>
        <RangeFilter from={from} to={to}>
          {sel("customer", "All customers", lk?.customers)}{sel("agent", "All agents", lk?.agents)}{sel("staff", "All staff", lk?.staff)}{sel("cashBook", "All cash books", lk?.cashBooks)}
          <select value={f.status ?? ""} onChange={(e) => setQuery({ status: e.target.value })}>
            <option value="">Any status</option><option value="waiting">Waiting approval</option><option value="cfo_approved">Approved</option><option value="rejected">Rejected</option>
          </select>
          <input placeholder="Search" defaultValue={f.q ?? ""} onKeyDown={(e) => e.key === "Enter" && setQuery({ q: (e.target as HTMLInputElement).value })} />
        </RangeFilter>
        {error && <ErrorBox error={error} />}
        {edit && lk && <RecordEditor r={edit} onDone={() => { setEdit(null); reload(); }} />}
        {lk && <Table rows={data} rowKey={(r) => r.id} cols={[
          { h: "Date", c: (r) => <D v={r.date} /> },
          { h: "No", c: (r) => r.invoiceId ? <a href={`#/invoices/${r.invoiceId}`}>{r.txnNo}</a> : r.txnNo },
          { h: "Customer", c: (r) => nameIn(lk.customers, r.customerId) },
          { h: "Service", c: (r) => r.application },
          { h: "Agent", c: (r) => nameIn(lk.agents, r.agentId) },
          { h: "Govt fee", r: true, c: (r) => <Money v={r.amount} />, total: (rs) => sum(rs, (x) => x.amount) },
          { h: "Service", r: true, c: (r) => <Money v={r.serviceCharge} />, total: (rs) => sum(rs, (x) => x.serviceCharge) },
          { h: "Cust. total", r: true, c: (r) => <Money v={r.custTotal} />, total: (rs) => sum(rs, (x) => x.custTotal) },
          ...(can(...FINANCE) ? [{ h: "Profit", r: true, c: (r: RecordRow) => <Money v={r.profit ?? 0} />, total: (rs: RecordRow[]) => sum(rs, (x) => x.profit ?? 0) }] : []),
          { h: "Status", c: (r) => <Badge text={r.status === "cfo_approved" ? "Approved" : r.status === "manager_approved" ? "Manager OK" : r.status === "rejected" ? "Rejected" : "Pending"} tone={r.status === "cfo_approved" ? "green" : r.status === "rejected" ? "red" : "amber"} /> },
          { h: "", c: (r) => (
            <span className="row">
              {mayChange(r) && <button className="lnk" onClick={() => setEdit(r)}>Edit</button>}
              {mgr && (r.status === "pending" || r.status === "manager_approved") && <button className="lnk" onClick={() => act(() => api.post(`/records/${r.id}/approve`, { version: r.rowVersion }), "Approved.").then(reload)}>Approve</button>}
              {mgr && mayChange(r) && r.status !== "rejected" && <button className="lnk red" onClick={() => { const reason = prompt("Reason for rejecting?") ?? ""; act(() => api.post(`/records/${r.id}/reject`, { reason, version: r.rowVersion }), "Rejected.").then(reload); }}>Reject</button>}
              {mgr && r.status === "rejected" && <button className="lnk" onClick={() => act(() => api.post(`/records/${r.id}/restore`, { version: r.rowVersion }), "Restored.").then(reload)}>Restore</button>}
              {mgr && mayChange(r) && !r.invoiceId && <ConfirmButton label="Delete" confirm="Delete this entry?" onClick={() => act(() => api.del(`/records/${r.id}`), "Deleted.").then(reload)} />}
            </span>
          ) },
        ]} />}
      </Card>
    </Page>
  );
}

function RecordEditor({ r, onDone }: { r: RecordRow; onDone: () => void }) {
  const lk = useLookups()!;
  const [v, setV] = useState({ ...r });
  const inv = !!r.invoiceId;
  const { can, has } = useAuth();
  const [overrideReason, setReason] = useState("");
  const auto = lk.settings.autoRules, locked = auto && !can(...MANAGERS);
  const moved = (["date", "customerId", "agentId", "application", "amount"] as const).some((k) => (v[k] || null) !== (r[k] || null));
  const typed = v.agentCommission !== r.agentCommission || v.agentFee !== r.agentFee || (!inv && (v.cusDiscount !== r.cusDiscount || v.serviceCharge !== r.serviceCharge));
  const answer = useRuleAnswer(auto && (moved || typed), { service: v.application, amount: v.amount, date: v.date, agentId: v.agentId || null, customerId: v.customerId || null });
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { if (answer && !answer.problem && moved) setV((o) => ({ ...o, ...ruled(answer), cusDiscount: inv ? o.cusDiscount : answer.discount ?? 0, serviceCharge: inv ? o.serviceCharge : answer.serviceCharge ?? o.serviceCharge })); }, [answer]);
  const used = r.ruleSnapshot ? JSON.parse(r.ruleSnapshot) as { service: string; notes: string[]; changed: { reason: string } | null } : null;
  const set = (p: Partial<RecordRow>) => setV({ ...v, ...p });
  const n = (k: keyof RecordRow, l: string, locked = false) => <label>{l}<input type="number" step="0.01" disabled={locked} value={v[k] as number} onChange={(e) => set({ [k]: num(e.target.value) } as Partial<RecordRow>)} /></label>;
  return (
    <Card title={`Edit ${r.txnNo} — ${r.application}`}>
      {inv && <p className="note">This row is an invoice line: change the service, amounts or customer on the invoice. Here you can set the agent, cash book, commission and staff.</p>}
      <form className="form g4" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.put(`/records/${r.id}`, { ...v, customerId: v.customerId || null, staffId: v.staffId || null, agentId: v.agentId || null, cashBookId: v.cashBookId || null, overrideReason, version: r.rowVersion }), "Saved.")) onDone(); }}>
        <label>Date<input type="date" disabled={inv} value={v.date} onChange={(e) => set({ date: e.target.value })} /></label>
        <label>Customer<select disabled={inv} value={v.customerId ?? ""} onChange={(e) => set({ customerId: e.target.value })}><option value="">—</option>{live(lk.customers, v.customerId ?? "").map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        <label>Service<input disabled={inv} value={v.application} onChange={(e) => set({ application: e.target.value })} /></label>
        <label>Application no<input disabled={inv} value={v.applicationNo} onChange={(e) => set({ applicationNo: e.target.value })} /></label>
        {n("amount", "Govt fee", inv)}{n("serviceCharge", "Service charge", inv)}{n("cusDiscount", "Discount", inv || locked)}{n("vatAmount", "VAT", inv)}
        <label>Paid from<select value={v.cashBookId ?? ""} onChange={(e) => set({ cashBookId: e.target.value })}><option value="">—</option>{live(lk.cashBooks, v.cashBookId ?? "").map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        <label>Agent<select value={v.agentId ?? ""} onChange={(e) => set({ agentId: e.target.value })}><option value="">—</option>{live(lk.agents, v.agentId ?? "").map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}</select></label>
        {n("agentCommission", "Agent commission", locked)}{n("agentFee", "Agent fee", locked)}
        <label>Staff<select value={v.staffId ?? ""} onChange={(e) => set({ staffId: e.target.value })}><option value="">—</option>{live(lk.staff, v.staffId ?? "").map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
        <RuleNote answer={answer} differs={!!answer && differs(answer, { agentCommission: v.agentCommission, agentFee: v.agentFee, cusDiscount: inv ? undefined : v.cusDiscount, serviceCharge: inv ? undefined : v.serviceCharge })} reason={overrideReason} setReason={setReason} />
        {used && !answer && <p className="wide small muted">{t("rule.savedWith", { service: used.service })} {used.notes?.join(" ")} {used.changed && t("rule.savedOther", { reason: used.changed.reason })}</p>}
        <div className="wide row"><button className="btn">Save</button><button type="button" className="btn2" onClick={onDone}>Cancel</button></div>
      </form>
      {has("documents") && <People r={r} lk={lk} onDone={onDone} />}
    </Card>
  );
}

/** Who the work is for and which PRO brought it. No amounts, so it stays possible after the approval. */
function People({ r, lk, onDone }: { r: RecordRow; lk: Lookups; onDone: () => void }) {
  const { data } = useApi<{ id: string; name: string; companyId: string; archivedAt: string | null }[]>("/company-employees");
  const [v, setV] = useState({ beneficiaryId: r.beneficiaryId ?? "", representativeId: r.representativeId ?? "" });
  const mine = lk.companies.filter((c) => c.customerId === r.customerId);
  const open = lk.companies.filter((c) => c.customerId === null);
  const company = (id: string) => [...mine, ...open].find((c) => c.id === id);
  const people = (data ?? []).filter((e) => e.id === r.beneficiaryId || (!e.archivedAt && company(e.companyId)));
  const pros = lk.representatives.filter((p) => p.id === r.representativeId || (!p.archived && p.isPro && r.customerId && (p.customerIds.includes(r.customerId) || mine.some((c) => p.companyIds.includes(c.id)))));
  return (
    <form className="form g4" style={{ marginTop: 14 }} onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.put(`/records/${r.id}/people`, { beneficiaryId: v.beneficiaryId || null, representativeId: v.representativeId || null }), t("people.saved"))) onDone(); }}>
      <label>{t("people.employee")}<select value={v.beneficiaryId} onChange={(e) => setV({ ...v, beneficiaryId: e.target.value })}><option value="">—</option>{people.map((e) => <option key={e.id} value={e.id}>{e.name} · {nameIn(lk.companies, e.companyId)}</option>)}</select></label>
      <label>{t("people.pro")}<select value={v.representativeId} onChange={(e) => setV({ ...v, representativeId: e.target.value })}><option value="">—</option>{pros.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}</select></label>
      <div><button className="btn2">{t("people.save")}</button></div>
    </form>
  );
}
