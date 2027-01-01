import { useState, type FormEvent } from "react";
import { api, qs } from "../api";
import { t } from "../i18n";
import { FINANCE, act, fmtDate, live, money, nameIn, num, setQuery, todayStr, useApi, useAuth, useLookups, useRoute, waLink, type Lookups } from "../lib";
import { Badge, Card, ConfirmButton, D, ErrorBox, Loading, Money, Page, RangeFilter, Stat, Table, Tabs, sum, useRange } from "../ui";
import { Scans } from "../files";

const PARTY_TYPES: [string, string][] = [["customer", "Customer"], ["cashBook", "Cash / bank / card"], ["agent", "Service agent"], ["staff", "Staff"], ["owner", "Partner"]];
const partyList = (lk: Lookups, type: string) =>
  type === "customer" ? lk.customers : type === "agent" ? lk.agents : type === "cashBook" ? live(lk.cashBooks) : type === "staff" ? lk.staff : lk.owners;

function PartyPicker({ label, type, id, onChange, lk }: { label: string; type: string; id: string; onChange: (type: string, id: string) => void; lk: Lookups }) {
  return (
    <>
      <label>{label}<select value={type} onChange={(e) => onChange(e.target.value, "")}>{PARTY_TYPES.map(([v, l]) => <option key={v} value={v}>{l}</option>)}</select></label>
      <label>&nbsp;<select required value={id} onChange={(e) => onChange(type, e.target.value)}><option value="">Choose…</option>{partyList(lk, type).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
    </>
  );
}

// ---------------- payments ----------------
interface PaymentRow { id: string; no: string; date: string; fromType: string; fromId: string; from: string; toType: string; toId: string; to: string; amount: number; note: string }
export function Payments() {
  const lk = useLookups();
  const { can } = useAuth();
  const { from, to } = useRange();
  const { data, error, reload } = useApi<PaymentRow[]>(`/payments${qs({ from, to })}`);
  const [v, setV] = useState({ date: todayStr(), fromType: "customer", fromId: "", toType: "cashBook", toId: "", amount: 0, note: "" });
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (v.fromType === "cashBook" && v.fromId && v.amount > 0) {
      // Warn before a bank goes below zero or a card goes over its limit.
      const books = await api.get<{ id: string; name: string; type: string; isCustomerCard: boolean; isServiceAgentCard: boolean; creditLimit: number; balance: number }[]>("/cash-books/summary").catch(() => []);
      const b = books.find((x) => x.id === v.fromId);
      let w = "";
      if (b && !b.isCustomerCard && !b.isServiceAgentCard && b.type === "debit" && b.balance - v.amount < -0.005) w = `${b.name} has only ${money(b.balance)} — after this payment it would be ${money(b.balance - v.amount)} (below zero).`;
      if (b && b.type === "credit" && b.creditLimit > 0 && b.balance + v.amount > b.creditLimit + 0.005) w = `${b.name} would owe ${money(b.balance + v.amount)} — over its limit of ${money(b.creditLimit)}.`;
      if (w && !confirm(w + "\n\nSave anyway?")) return;
    }
    if (await act(() => api.post("/payments", { ...v, allocations: [] }), "Payment saved.")) { setV({ ...v, fromId: "", amount: 0, note: "" }); reload(); }
  };
  return (
    <Page title="Payments">
      {lk && <Card title="Record a payment or transfer">
        <form className="form g4" onSubmit={submit}>
          <label>Date<input type="date" required value={v.date} onChange={(e) => setV({ ...v, date: e.target.value })} /></label>
          <PartyPicker label="From" type={v.fromType} id={v.fromId} lk={lk} onChange={(t, i) => setV({ ...v, fromType: t, fromId: i })} />
          <label>Amount<input type="number" step="0.01" min="0.01" required value={v.amount || ""} onChange={(e) => setV({ ...v, amount: num(e.target.value) })} /></label>
          <label>&nbsp;</label>
          <PartyPicker label="To" type={v.toType} id={v.toId} lk={lk} onChange={(t, i) => setV({ ...v, toType: t, toId: i })} />
          <label>Note<input value={v.note} onChange={(e) => setV({ ...v, note: e.target.value })} /></label>
          <div className="wide row"><button className="btn">Save payment</button><span className="muted small">Customer payments settle the oldest bills first. To pay a specific invoice, open the invoice.</span></div>
        </form>
      </Card>}
      <Card>
        <RangeFilter from={from} to={to} />
        {error && <ErrorBox error={error} />}
        <Table rows={data} rowKey={(r) => r.id} cols={[
          { h: "No", c: (r) => <a href={`#/receipt/${r.id}`}>{r.no}</a> }, { h: "Date", c: (r) => <D v={r.date} /> },
          { h: "From", c: (r) => r.from }, { h: "To", c: (r) => r.to }, { h: "Note", c: (r) => r.note },
          { h: "Amount", r: true, c: (r) => <Money v={r.amount} />, total: (rs) => sum(rs, (x) => x.amount) },
          { h: "", c: (r) => can(...FINANCE) && <ConfirmButton label="Delete" confirm={`Delete payment ${r.no}?`} onClick={() => act(() => api.del(`/payments/${r.id}`), "Deleted.").then(reload)} /> },
        ]} />
      </Card>
    </Page>
  );
}

export function Receipt({ id }: { id: string }) {
  const lk = useLookups();
  const { data, error } = useApi<PaymentRow & { allocations: { targetId: string; amount: number }[] }>(`/payments/${id}`);
  if (error) return <Page title="Receipt"><ErrorBox error={error} /></Page>;
  if (!data || !lk) return <Page title="Receipt"><Loading /></Page>;
  const s = lk.settings;
  return (
    <Page title={`Receipt ${data.no}`} actions={<>
      <button className="btn2" onClick={() => window.print()}>Print</button>
      {(() => { const c = data.fromType === "customer" ? lk.customers.find((x) => x.id === data.fromId) : undefined; return c?.phone ? <a className="btn2" target="_blank" rel="noreferrer" href={waLink(c.phone, `Dear ${c.name}, we received ${s.currency} ${money(data.amount)} on ${fmtDate(data.date)} (receipt ${data.no}). Thank you — ${s.businessName}.`)}>WhatsApp</a> : null; })()}
    </>}>
      <div className="doc" style={{ maxWidth: 640 }}>
        <div className="doc-head">
          <div><div style={{ fontSize: 18, fontWeight: 700 }}>{s.businessName}</div><div className="small">{s.address}</div>{s.trn && <div className="small">TRN {s.trn}</div>}</div>
          <div style={{ textAlign: "right" }}><div className="doc-title">{data.fromType === "customer" ? "Receipt" : "Payment voucher"}</div><b>{data.no}</b><div>{fmtDate(data.date)}</div></div>
        </div>
        <table><tbody>
          <tr><td className="muted">{data.fromType === "customer" ? "Received from" : "From"}</td><td><b>{data.from}</b></td></tr>
          <tr><td className="muted">{data.fromType === "customer" ? "Into" : "To"}</td><td>{data.to}</td></tr>
          <tr><td className="muted">Amount</td><td><b>{s.currency} {money(data.amount)}</b></td></tr>
          {data.note && <tr><td className="muted">For</td><td>{data.note}</td></tr>}
        </tbody></table>
        <p style={{ marginTop: 40 }} className="row"><span style={{ flex: 1 }}>Received by: ____________________</span><span>Signature: ____________________</span></p>
      </div>
    </Page>
  );
}

// ---------------- expenses ----------------
interface ExpenseRow { expense: { id: string; type: string; date: string; category: string; amount: number; vatAmount: number; note: string; paidFromType: string; paidFromId: string; ownerId: string | null; hrStaffId: string | null; payrollLineId: string | null }; paidFrom: string; staff: string | null }
export function Expenses() {
  const lk = useLookups();
  const { can } = useAuth();
  const { query } = useRoute();
  const { from, to } = useRange();
  const type = query.get("type") ?? "";
  const { data, error, reload } = useApi<ExpenseRow[]>(`/expenses${qs({ from, to, type })}`);
  const blank = { type: "expense", date: todayStr(), category: "", amount: 0, vatAmount: 0, supplierTrn: "", supplierBillNo: "", paidFromType: "cashBook", paidFromId: "", note: "", ownerId: "", hrStaffId: "" };
  const [v, setV] = useState(blank);
  const [scanFor, setScanFor] = useState<string | null>(null);
  if (!lk) return <Page title="Expenses"><Loading /></Page>;
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const body = { ...v, ownerId: v.ownerId || null, hrStaffId: v.hrStaffId || null, category: v.type === "owner_withdrawal" ? "Partner withdrawal" : v.category || "Other" };
    if (await act(() => api.post("/expenses", body), "Saved.")) { setV({ ...blank, date: v.date, paidFromId: v.paidFromId }); reload(); }
  };
  return (
    <Page title="Expenses">
      <Card title="Add">
        <form className="form g4" onSubmit={submit}>
          <label>Type<select value={v.type} onChange={(e) => setV({ ...v, type: e.target.value })}>
            <option value="expense">Business expense</option><option value="staff_advance">Staff advance / loan</option><option value="owner_withdrawal">Partner withdrawal</option>
          </select></label>
          <label>Date<input type="date" required value={v.date} onChange={(e) => setV({ ...v, date: e.target.value })} /></label>
          {v.type === "expense" && <label>Category<select required value={v.category} onChange={(e) => setV({ ...v, category: e.target.value })}><option value="">Choose…</option>{lk.settings.expenseCategories.map((c) => <option key={c}>{c}</option>)}</select></label>}
          {v.type === "staff_advance" && <label>Staff<select required value={v.hrStaffId} onChange={(e) => setV({ ...v, hrStaffId: e.target.value })}><option value="">Choose…</option>{lk.staff.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>}
          {v.type === "owner_withdrawal" && <label>Partner<select required value={v.ownerId} onChange={(e) => setV({ ...v, ownerId: e.target.value })}><option value="">Choose…</option>{lk.owners.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}</select></label>}
          <label>Amount (incl. VAT)<input type="number" step="0.01" min="0.01" required value={v.amount || ""} onChange={(e) => setV({ ...v, amount: num(e.target.value) })} /></label>
          <label>Paid from<select value={v.paidFromType} onChange={(e) => setV({ ...v, paidFromType: e.target.value, paidFromId: "" })}><option value="cashBook">Cash / bank / card</option><option value="staff">Staff (cash they hold)</option></select></label>
          <label>&nbsp;<select required value={v.paidFromId} onChange={(e) => setV({ ...v, paidFromId: e.target.value })}><option value="">Choose…</option>{(v.paidFromType === "staff" ? lk.staff : lk.cashBooks).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
          {v.type === "expense" && <>
            <label>VAT included<input type="number" step="0.01" min="0" value={v.vatAmount || ""} onChange={(e) => setV({ ...v, vatAmount: num(e.target.value) })} /></label>
            {v.vatAmount > 0 && <><label>Supplier TRN<input value={v.supplierTrn} onChange={(e) => setV({ ...v, supplierTrn: e.target.value })} /></label><label>Supplier bill no<input value={v.supplierBillNo} onChange={(e) => setV({ ...v, supplierBillNo: e.target.value })} /></label></>}
          </>}
          <label className="wide">Note<input value={v.note} onChange={(e) => setV({ ...v, note: e.target.value })} /></label>
          <div className="wide"><button className="btn">Save</button></div>
        </form>
      </Card>
      <Card>
        <RangeFilter from={from} to={to}>
          <select aria-label={t("ui.type")} value={type} onChange={(e) => setQuery({ type: e.target.value })}><option value="">All types</option><option value="expense">Expenses</option><option value="staff_advance">Staff advances</option><option value="owner_withdrawal">Partner withdrawals</option><option value="vat_payment">VAT payments</option></select>
        </RangeFilter>
        {error && <ErrorBox error={error} />}
        {scanFor && <Scans ownerType="expense" ownerId={scanFor} title="Receipts / bills" onClose={() => setScanFor(null)} />}
        <Table rows={data} rowKey={(r) => r.expense.id} cols={[
          { h: "Date", c: (r) => <D v={r.expense.date} /> },
          { h: "Category", c: (r) => <>{r.expense.category}{r.staff && <div className="small muted">{r.staff}</div>}{r.expense.ownerId && <div className="small muted">{nameIn(lk.owners, r.expense.ownerId)}</div>}</> },
          { h: "Paid from", c: (r) => r.paidFrom }, { h: "Note", c: (r) => r.expense.note },
          { h: "VAT", r: true, c: (r) => r.expense.vatAmount ? <Money v={r.expense.vatAmount} /> : "", total: (rs) => sum(rs, (x) => x.expense.vatAmount) },
          { h: "Amount", r: true, c: (r) => <Money v={r.expense.amount} />, total: (rs) => sum(rs, (x) => x.expense.amount) },
          { h: "", c: (r) => <span className="row"><button className="lnk" onClick={() => setScanFor(r.expense.id)}>Receipt</button>{can(...FINANCE) && !r.expense.payrollLineId && <ConfirmButton label="Delete" confirm="Delete this expense?" onClick={() => act(() => api.del(`/expenses/${r.expense.id}`), "Deleted.").then(reload)} />}</span> },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- cash books ----------------
interface BookSummary { id: string; name: string; type: string; isCustomerCard: boolean; isServiceAgentCard: boolean; creditLimit: number; balance: number; available: number | null }
export function CashBooks() {
  const { data, error } = useApi<BookSummary[]>("/cash-books/summary");
  const real = (data ?? []).filter((b) => !b.isCustomerCard && !b.isServiceAgentCard);
  const cash = real.filter((b) => b.type === "debit");
  const owed = real.filter((b) => b.type !== "debit");
  return (
    <Page title="Cash & bank" actions={<a className="btn2" href="#/lists/cash-books">Manage accounts</a>}>
      {error && <ErrorBox error={error} />}
      <div className="grid">
        <Stat label="Cash & bank total" value={money(sum(cash, (b) => b.balance))} tone="green" />
        <Stat label="Cards & loans owed" value={money(sum(owed, (b) => b.balance))} tone="red" />
      </div>
      <Card>
        <Table rows={data} onRow={(r) => (location.hash = `/cash-books/${r.id}`)} cols={[
          { h: "Account", c: (r) => <b>{r.name}</b> },
          { h: "Type", c: (r) => r.isCustomerCard ? <Badge text="Customer card" /> : r.isServiceAgentCard ? <Badge text="Agent card" /> : <Badge text={r.type === "debit" ? "Cash / bank" : r.type === "credit" ? "Credit card" : "Loan"} tone={r.type === "debit" ? "green" : "amber"} /> },
          { h: "Balance / owed", r: true, c: (r) => <Money v={r.balance} /> },
          { h: "Available", r: true, c: (r) => r.available !== null ? <Money v={r.available} /> : "" },
        ]} />
      </Card>
    </Page>
  );
}

export function CashBookStatement({ id }: { id: string }) {
  const { from, to } = useRange();
  const { data, error } = useApi<{ cashBook: { name: string; type: string }; opening: number; closing: number; liability: boolean; rows: { date: string; kind: string; ref: string; detail: string; in: number; out: number; balance: number }[] }>(`/cash-books/${id}/statement${qs({ from, to })}`);
  return (
    <Page title={data ? data.cashBook.name : "Statement"} actions={<button className="btn2" onClick={() => window.print()}>Print</button>}>
      {error && <ErrorBox error={error} />}
      <Card>
        <RangeFilter from={from} to={to} />
        {data && <>
          <div className="grid">
            <Stat label={data.liability ? "Owed at start" : "Opening balance"} value={money(data.opening)} />
            <Stat label="Money in" value={money(sum(data.rows, (r) => r.in))} tone="green" />
            <Stat label="Money out" value={money(sum(data.rows, (r) => r.out))} tone="red" />
            <Stat label={data.liability ? "Owed at end" : "Closing balance"} value={money(data.closing)} />
          </div>
          <Table rows={data.rows} cols={[
            { h: "Date", c: (r) => <D v={r.date} /> }, { h: "Type", c: (r) => r.kind }, { h: "Ref", c: (r) => r.ref }, { h: "Detail", c: (r) => r.detail },
            { h: "In", r: true, c: (r) => r.in ? <Money v={r.in} /> : "" }, { h: "Out", r: true, c: (r) => r.out ? <Money v={r.out} /> : "" },
            { h: data.liability ? "Owed" : "Balance", r: true, c: (r) => <Money v={r.balance} /> },
          ]} />
        </>}
      </Card>
    </Page>
  );
}

// ---------------- reconcile & adjustments ----------------
interface Adj { id: string; adjNo: string; date: string; accountType: string; accountId: string; amount: number; category: string; reason: string; status: string; decisionNote: string; rowVersion: number }
interface Rec { id: string; date: string; accountType: string; accountId: string; systemBalance: number; actualBalance: number; variance: number; note: string; resolutionStatus: string | null }
export function Adjustments() {
  const lk = useLookups();
  const { can } = useAuth();
  const adj = useApi<Adj[]>("/adjustments");
  const recs = useApi<Rec[]>("/reconciliations");
  const [r, setR] = useState({ date: todayStr(), accountType: "cashBook", accountId: "", actualBalance: 0, note: "", createAdjustment: true });
  const [a, setA] = useState({ date: todayStr(), accountType: "cashBook", accountId: "", amount: 0, category: "Correction", reason: "" });
  if (!lk) return <Page title="Reconcile & adjust"><Loading /></Page>;
  const acct = (t: string, id: string) => t === "agent" ? nameIn(lk.agents, id) : nameIn(lk.cashBooks, id);
  const reload = () => { adj.reload(); recs.reload(); };
  return (
    <Page title="Reconcile & adjust">
      <div className="cols2">
        <Card title="Count / reconcile an account">
          <form className="form g2" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post("/reconciliations", r), "Reconciliation saved.")) reload(); }}>
            <label>Date<input type="date" value={r.date} onChange={(e) => setR({ ...r, date: e.target.value })} /></label>
            <label>Account type<select value={r.accountType} onChange={(e) => setR({ ...r, accountType: e.target.value, accountId: "" })}><option value="cashBook">Cash / bank / card</option><option value="agent">Service agent</option></select></label>
            <label>Account<select required value={r.accountId} onChange={(e) => setR({ ...r, accountId: e.target.value })}><option value="">Choose…</option>{(r.accountType === "agent" ? lk.agents : lk.cashBooks).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
            <label>Actual balance (counted / bank)<input type="number" step="0.01" required value={r.actualBalance} onChange={(e) => setR({ ...r, actualBalance: num(e.target.value) })} /></label>
            <label className="wide">Note<input value={r.note} onChange={(e) => setR({ ...r, note: e.target.value })} /></label>
            <label className="check wide"><input type="checkbox" checked={r.createAdjustment} onChange={(e) => setR({ ...r, createAdjustment: e.target.checked })} /> Create an adjustment for any difference (needs owner/CFO approval)</label>
            <div className="wide"><button className="btn">Reconcile</button></div>
          </form>
        </Card>
        <Card title="Manual adjustment">
          <form className="form g2" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post("/adjustments", a), "Adjustment sent for approval.")) { setA({ ...a, amount: 0, reason: "" }); reload(); } }}>
            <label>Date<input type="date" value={a.date} onChange={(e) => setA({ ...a, date: e.target.value })} /></label>
            <label>Account type<select value={a.accountType} onChange={(e) => setA({ ...a, accountType: e.target.value, accountId: "" })}><option value="cashBook">Cash / bank / card</option><option value="agent">Service agent</option></select></label>
            <label>Account<select required value={a.accountId} onChange={(e) => setA({ ...a, accountId: e.target.value })}><option value="">Choose…</option>{(a.accountType === "agent" ? lk.agents : lk.cashBooks).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
            <label>Amount (+ adds, − reduces)<input type="number" step="0.01" required value={a.amount || ""} onChange={(e) => setA({ ...a, amount: num(e.target.value) })} /></label>
            <label>Category<input value={a.category} onChange={(e) => setA({ ...a, category: e.target.value })} /></label>
            <label>Reason<input required value={a.reason} onChange={(e) => setA({ ...a, reason: e.target.value })} /></label>
            <div className="wide"><button className="btn">Send for approval</button></div>
          </form>
        </Card>
      </div>
      <Card title="Adjustments">
        <Table rows={adj.data} rowKey={(x) => x.id} cols={[
          { h: "No", c: (x) => x.adjNo }, { h: "Date", c: (x) => <D v={x.date} /> }, { h: "Account", c: (x) => acct(x.accountType, x.accountId) },
          { h: "Reason", c: (x) => x.reason }, { h: "Amount", r: true, c: (x) => <Money v={x.amount} /> },
          { h: "Status", c: (x) => <Badge text={x.status} tone={x.status === "approved" ? "green" : x.status === "rejected" ? "red" : "amber"} /> },
          { h: "", c: (x) => x.status === "pending" && can("owner", "cfo") && <span className="row">
            <button className="lnk" onClick={() => act(() => api.post(`/adjustments/${x.id}/approve`, { version: x.rowVersion }), "Approved.").then(reload)}>Approve</button>
            <button className="lnk red" onClick={() => act(() => api.post(`/adjustments/${x.id}/reject`, { note: prompt("Reason?") ?? "", version: x.rowVersion }), "Rejected.").then(reload)}>Reject</button>
          </span> },
        ]} />
      </Card>
      <Card title="Reconciliations">
        <Table rows={recs.data} rowKey={(x) => x.id} cols={[
          { h: "Date", c: (x) => <D v={x.date} /> }, { h: "Account", c: (x) => acct(x.accountType, x.accountId) },
          { h: "System", r: true, c: (x) => <Money v={x.systemBalance} /> }, { h: "Actual", r: true, c: (x) => <Money v={x.actualBalance} /> },
          { h: "Difference", r: true, c: (x) => <Money v={x.variance} /> },
          { h: "Status", c: (x) => <Badge text={x.resolutionStatus ?? "—"} tone={x.resolutionStatus === "resolved" ? "green" : "amber"} /> }, { h: "Note", c: (x) => x.note },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- credit cards ----------------
interface CardStatus { cashBook: { id: string; name: string; statementDay: number | null; dueDay: number | null }; owed: number; limit: number; available: number; usedPercent: number; statement: { statementDate: string; dueDate: string; amount: number; minimumDue: number } | null; state: string; due: number; dueDate: string | null; alert: boolean }
export function Cards() {
  const lk = useLookups();
  const { data, error, reload } = useApi<CardStatus[]>("/cards");
  const [pay, setPay] = useState<{ id: string; amount: number; from: string } | null>(null);
  const [st, setSt] = useState({ cashBookId: "", statementDate: todayStr(), dueDate: "", amount: 0, minimumDue: 0 });
  return (
    <Page title="Credit cards">
      {error && <ErrorBox error={error} />}
      <Card>
        <Table rows={data} rowKey={(r) => r.cashBook.id} cols={[
          { h: "Card", c: (r) => <a href={`#/cash-books/${r.cashBook.id}`}>{r.cashBook.name}</a> },
          { h: "Limit", r: true, c: (r) => <Money v={r.limit} /> }, { h: "Owed", r: true, c: (r) => <Money v={r.owed} /> },
          { h: "Available", r: true, c: (r) => <Money v={r.available} /> }, { h: "Used", r: true, c: (r) => <span className={r.alert ? "neg" : ""}>{r.usedPercent.toFixed(0)}%</span> },
          { h: "Statement", c: (r) => r.statement ? <>{money(r.statement.amount)} · {fmtDate(r.statement.statementDate)}</> : <span className="muted">—</span> },
          { h: "Due", c: (r) => r.due > 0 ? <Badge text={`${money(r.due)} by ${fmtDate(r.dueDate)}`} tone={r.state === "overdue" ? "red" : "amber"} /> : <Badge text={r.state === "paid" ? "Paid" : "Nothing due"} tone="green" /> },
          { h: "", c: (r) => <button className="btn2 sm" onClick={() => setPay({ id: r.cashBook.id, amount: r.due || r.owed, from: "" })}>Pay</button> },
        ]} />
        {pay && lk && (
          <form className="row" style={{ marginTop: 10 }} onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post(`/cards/${pay.id}/pay`, { date: todayStr(), fromCashBookId: pay.from, amount: pay.amount }), "Card payment saved.")) { setPay(null); reload(); } }}>
            <b>Pay {nameIn(lk.cashBooks, pay.id)}</b>
            <input type="number" step="0.01" min="0.01" value={pay.amount} onChange={(e) => setPay({ ...pay, amount: num(e.target.value) })} style={{ width: 130 }} />
            <select aria-label={t("ui.payFrom")} required value={pay.from} onChange={(e) => setPay({ ...pay, from: e.target.value })}><option value="">From bank…</option>{lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
            <button className="btn sm">Save</button><button type="button" className="lnk" onClick={() => setPay(null)}>Cancel</button>
          </form>
        )}
      </Card>
      {lk && <Card title="Add a card statement">
        <form className="form g4" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post("/card-statements", st), "Statement saved.")) reload(); }}>
          <label>Card<select required value={st.cashBookId} onChange={(e) => setSt({ ...st, cashBookId: e.target.value })}><option value="">Choose…</option>{lk.cashBooks.filter((c) => !c.archived && c.type === "credit").map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
          <label>Statement date<input type="date" required value={st.statementDate} onChange={(e) => setSt({ ...st, statementDate: e.target.value })} /></label>
          <label>Due date<input type="date" required value={st.dueDate} onChange={(e) => setSt({ ...st, dueDate: e.target.value })} /></label>
          <label>Statement amount<input type="number" step="0.01" required value={st.amount || ""} onChange={(e) => setSt({ ...st, amount: num(e.target.value) })} /></label>
          <label>Minimum due<input type="number" step="0.01" value={st.minimumDue || ""} onChange={(e) => setSt({ ...st, minimumDue: num(e.target.value) })} /></label>
          <div className="wide"><button className="btn">Save statement</button></div>
        </form>
      </Card>}
    </Page>
  );
}

// ---------------- loans ----------------
interface LoanView { cashBook: { id: string; name: string }; detail: { lender: string; loanAmount: number; startDate: string | null; interestRate: number; installment: number; dueDay: number | null; payFromCashBookId: string | null; remindDays: number } | null; owed: number; repaid: number; received: number; interestPaid: number; paidThisMonth: boolean; nextDue: string | null; daysToDue: number | null; status: string; remaining: number | null; history: { date: string; kind: string; amount: number; note: string; other: string }[] }
export function Loans() {
  const lk = useLookups();
  const { data, error, reload } = useApi<LoanView[]>("/loans");
  const [open, setOpen] = useState<string | null>(null);
  return (
    <Page title="Loans">
      {error && <ErrorBox error={error} />}
      {data?.length === 0 && <Card><p className="muted">No loans. Add a cash book of type “Loan” under <a href="#/lists/cash-books">Cash books & cards</a>.</p></Card>}
      {data?.map((l) => (
        <Card key={l.cashBook.id} title={l.cashBook.name} actions={<>
          <Badge text={l.status} tone={l.status === "overdue" ? "red" : l.status === "due" ? "amber" : "green"} />
          <button className="btn2 sm" onClick={() => setOpen(open === l.cashBook.id ? null : l.cashBook.id)}>{open === l.cashBook.id ? "Close" : "Details & pay"}</button>
        </>}>
          <div className="grid">
            <Stat label="Owed" value={money(l.owed)} tone="red" />
            <Stat label="Repaid" value={money(l.repaid)} />
            <Stat label="Interest paid" value={money(l.interestPaid)} />
            <Stat label="Next due" value={l.nextDue ? fmtDate(l.nextDue) : "—"} sub={l.remaining ? `${l.remaining} instalments left` : undefined} />
          </div>
          {open === l.cashBook.id && lk && <LoanDetail l={l} lk={lk} onSaved={reload} />}
        </Card>
      ))}
    </Page>
  );
}
function LoanDetail({ l, lk, onSaved }: { l: LoanView; lk: Lookups; onSaved: () => void }) {
  const d = l.detail;
  const [v, setV] = useState({ lender: d?.lender ?? "", loanAmount: d?.loanAmount ?? 0, startDate: d?.startDate ?? "", interestRate: d?.interestRate ?? 0, installment: d?.installment ?? 0, dueDay: d?.dueDay ?? 0, payFromCashBookId: d?.payFromCashBookId ?? "", remindDays: d?.remindDays ?? 5 });
  const [p, setP] = useState({ date: todayStr(), fromCashBookId: d?.payFromCashBookId ?? "", amount: d?.installment ?? 0 });
  const sched = useApi<{ date: string; payment: number; interest: number; principal: number; balance: number }[]>(`/loans/${l.cashBook.id}/schedule`);
  const banks = lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);
  return (
    <>
      <form className="form g4" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.put(`/loans/${l.cashBook.id}/details`, { ...v, startDate: v.startDate || null, dueDay: v.dueDay || null, payFromCashBookId: v.payFromCashBookId || null }), "Saved.")) { onSaved(); sched.reload(); } }}>
        <label>Lender<input value={v.lender} onChange={(e) => setV({ ...v, lender: e.target.value })} /></label>
        <label>Loan amount<input type="number" step="0.01" value={v.loanAmount} onChange={(e) => setV({ ...v, loanAmount: num(e.target.value) })} /></label>
        <label>Start date<input type="date" value={v.startDate} onChange={(e) => setV({ ...v, startDate: e.target.value })} /></label>
        <label>Interest % a year<input type="number" step="0.01" value={v.interestRate} onChange={(e) => setV({ ...v, interestRate: num(e.target.value) })} /></label>
        <label>Monthly instalment<input type="number" step="0.01" value={v.installment} onChange={(e) => setV({ ...v, installment: num(e.target.value) })} /></label>
        <label>Due day (1–31)<input type="number" min="1" max="31" value={v.dueDay || ""} onChange={(e) => setV({ ...v, dueDay: num(e.target.value) })} /></label>
        <label>Usually paid from<select value={v.payFromCashBookId} onChange={(e) => setV({ ...v, payFromCashBookId: e.target.value })}><option value="">—</option>{banks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        <label>Remind days before<input type="number" value={v.remindDays} onChange={(e) => setV({ ...v, remindDays: num(e.target.value) })} /></label>
        <div className="wide"><button className="btn2">Save loan details</button></div>
      </form>
      <h3>Pay an instalment</h3>
      <form className="row" onSubmit={async (e) => { e.preventDefault(); if (await act(async () => { const r = await api.post<{ principal: number; interest: number }>(`/loans/${l.cashBook.id}/pay`, p); return r; }, "Instalment saved — interest booked as an expense.")) { onSaved(); sched.reload(); } }}>
        <input type="date" value={p.date} onChange={(e) => setP({ ...p, date: e.target.value })} />
        <input type="number" step="0.01" min="0.01" value={p.amount} onChange={(e) => setP({ ...p, amount: num(e.target.value) })} style={{ width: 130 }} />
        <select aria-label={t("ui.payFrom")} required value={p.fromCashBookId} onChange={(e) => setP({ ...p, fromCashBookId: e.target.value })}><option value="">From…</option>{banks.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
        <button className="btn sm">Pay</button>
      </form>
      <h3>Repayment plan</h3>
      <Table rows={sched.data} empty="Set the instalment and due day to see the plan." cols={[
        { h: "Date", c: (r) => <D v={r.date} /> }, { h: "Payment", r: true, c: (r) => <Money v={r.payment} /> }, { h: "Interest", r: true, c: (r) => <Money v={r.interest} /> },
        { h: "Principal", r: true, c: (r) => <Money v={r.principal} /> }, { h: "Balance", r: true, c: (r) => <Money v={r.balance} /> },
      ]} />
      <h3>History</h3>
      <Table rows={l.history} cols={[{ h: "Date", c: (r) => <D v={r.date} /> }, { h: "Type", c: (r) => r.kind }, { h: "With", c: (r) => r.other }, { h: "Note", c: (r) => r.note }, { h: "Amount", r: true, c: (r) => <Money v={r.amount} /> }]} />
    </>
  );
}

// ---------------- bank statement import ----------------
interface BankLine { id: string; date: string; description: string; amount: number; matchType: string | null; matchId: string | null; matchLabel: string }
export function BankImport() {
  const lk = useLookups();
  const { query } = useRoute();
  const book = query.get("book") ?? "";
  const lines = useApi<BankLine[]>(book ? `/bank-lines?cashBookId=${book}` : null);
  const [csv, setCsv] = useState("");
  const [tab, setTab] = useState("unmatched");
  if (!lk) return <Page title="Bank statement"><Loading /></Page>;
  const rows = (lines.data ?? []).filter((l) => tab === "all" || (tab === "matched" ? !!l.matchId : !l.matchId));
  const bookIt = async (l: BankLine) => {
    const category = prompt(`Expense category for "${l.description}"?`, "Bank charges");
    if (!category) return;
    await act(() => api.post(`/bank-lines/${l.id}/book`, { category, vatAmount: 0 }), "Booked as an expense.");
    lines.reload();
  };
  return (
    <Page title="Bank statement">
      <Card>
        <div className="row"><label>Bank account
          <select aria-label={t("ui.account")} value={book} onChange={(e) => setQuery({ book: e.target.value })}><option value="">Choose…</option>{lk.cashBooks.filter((c) => !c.archived && !c.isCustomerCard && !c.isServiceAgentCard).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>
        </label></div>
      </Card>
      {book && <>
        <Card title="Import">
          <p className="muted small">Paste the statement as CSV (from Excel or your bank): <b>date, description, amount</b> (− for money out) or <b>date, description, debit, credit</b>. Lines that match a payment, expense or govt fee within 3 days are matched automatically.</p>
          <textarea rows={6} style={{ width: "100%" }} value={csv} onChange={(e) => setCsv(e.target.value)} placeholder={"2026-12-01,Card payment,-250.00\n02/12/2026,Customer transfer,1500"} />
          <div className="row" style={{ marginTop: 8 }}>
            <input type="file" aria-label={t("ui.file")} accept=".csv,.txt" onChange={async (e) => { const f = e.target.files?.[0]; if (f) setCsv(await f.text()); }} />
            <button className="btn" onClick={async () => {
              await act(async () => { const r = await api.post<{ added: number; matched: number; skipped: number }>("/bank-lines/import", { cashBookId: book, csv }); alert(`${r.added} lines added, ${r.matched} matched, ${r.skipped} already imported.`); setCsv(""); }); lines.reload();
            }}>Import</button>
          </div>
        </Card>
        <Card>
          <Tabs value={tab} onChange={setTab} tabs={[["unmatched", "Not matched"], ["matched", "Matched"], ["all", "All"]]} />
          <Table rows={lines.data ? rows : undefined} rowKey={(l) => l.id} cols={[
            { h: "Date", c: (l) => <D v={l.date} /> }, { h: "Description", c: (l) => l.description },
            { h: "Amount", r: true, c: (l) => <Money v={l.amount} /> },
            { h: "Matched to", c: (l) => l.matchId ? <span className="row">{l.matchLabel}<button className="lnk red" onClick={() => act(() => api.post(`/bank-lines/${l.id}/match`, { matchType: null, matchId: null }), "Unmatched.").then(lines.reload)}>Unmatch</button></span> : l.amount < 0 ? <button className="btn2 sm" onClick={() => bookIt(l)}>Book as expense</button> : <span className="muted small">Record it under Payments</span> },
            { h: "", c: (l) => <ConfirmButton label="Remove" confirm="Remove this line?" onClick={() => act(() => api.del(`/bank-lines/${l.id}`)).then(lines.reload)} /> },
          ]} />
        </Card>
      </>}
    </Page>
  );
}
