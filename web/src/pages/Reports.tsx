import { useState } from "react";
import { api, qs } from "../api";
import { t } from "../i18n";
import { OFFICE } from "../nav";
import { FINANCE, act, fmtDate, money, nameIn, setQuery, todayStr, useApi, useAuth, useLookups, useRoute, waLink, type Settings } from "../lib";
import { Badge, Card, D, ErrorBox, Facts, Loading, LookBack, Money, Page, RangeFilter, Stat, Table, sum, useRange } from "../ui";

// ---------------- customers ----------------
interface CustRow { id: string; name: string; phone: string; tier: string; creditLimit: number | null; onHold: boolean; balance: number; entries: number; lastDate: string | null; billed: number }
export function Customers() {
  const { data, error } = useApi<CustRow[]>("/reports/customers");
  const [q, setQ] = useState("");
  const lk = useLookups(), { session } = useAuth();
  const group = new Map(lk?.customers.map((c) => [c.id, nameIn(lk.customerGroups, c.groupId)]));
  const rows = data?.filter((c) => (c.name + " " + c.phone).toLowerCase().includes(q.toLowerCase()));
  return (
    <Page title="Customers" actions={<><a className="btn2" href="#/lists/customers">Add / edit customers</a>{!session?.readOnly && <a className="btn" href="#/lists/customers?new=1">+ {t("cust.new")}</a>}</>}>
      {error && <ErrorBox error={error} />}
      <div className="grid">
        <Stat label="Customers" value={data?.length ?? "…"} />
        <Stat label="They owe us" value={money(sum((data ?? []).filter((c) => c.balance > 0), (c) => c.balance))} tone="amber" />
        <Stat label="Advances held" value={money(-sum((data ?? []).filter((c) => c.balance < 0), (c) => c.balance))} />
      </div>
      <Card>
        <div className="row filters"><input type="search" aria-label={t("search.button")} placeholder="Search name or phone" value={q} onChange={(e) => setQ(e.target.value)} /></div>
        <Table rows={rows} onRow={(c) => (location.hash = `/customers/${c.id}`)} cols={[
          { h: "Customer", c: (c) => <><b>{c.name}</b>{c.onHold && <> <Badge text="On hold" tone="red" /></>}</> },
          { h: "Phone", c: (c) => c.phone }, { h: t("cust.group"), c: (c) => group.get(c.id) ?? "" }, { h: "Type", c: (c) => <span className="first-big">{c.tier}</span> },
          { h: "Entries", r: true, c: (c) => c.entries }, { h: "Last", c: (c) => <D v={c.lastDate} /> },
          { h: "Credit limit", r: true, c: (c) => c.creditLimit !== null ? <Money v={c.creditLimit} /> : "" },
          { h: "Balance", r: true, c: (c) => <Money v={c.balance} />, total: (rs) => sum(rs, (x) => x.balance) },
        ]} />
      </Card>
    </Page>
  );
}

interface Statement {
  customer: { id: string; name: string; phone: string; address: string; vatTrn: string }; from: string; to: string; opening: number; closing: number; balance: number;
  lines: { date: string; ref: string; detail: string; debit: number; credit: number; balance: number }[];
  openItems: { id: string; kind: string; number: string; date: string; total: number; outstanding: number; days: number }[]; settings: Settings;
}
export function CustomerStatement({ id }: { id: string }) {
  const { allows } = useAuth();
  const { from, to } = useRange(todayStr().slice(0, 5) + "01-01");
  const { data, error } = useApi<Statement>(`/reports/customers/${id}/statement${qs({ from, to })}`);
  if (error) return <Page title="Statement"><ErrorBox error={error} /></Page>;
  if (!data) return <Page title="Statement"><Loading /></Page>;
  const s = data.settings;
  const see = (to: string, key: "cust.invoices" | "cust.work" | "cust.entries", module: string) => allows({ module, roles: OFFICE }) && <a className="btn2" href={"#" + to}>{t(key)}</a>;
  const wa = data.customer.phone ? waLink(data.customer.phone, `Dear ${data.customer.name}, your balance with ${s.businessName} is ${s.currency} ${money(data.balance)}. Thank you.`) : null;
  return (
    <Page title={`Statement — ${data.customer.name}`} actions={<>
      {see(`/invoices?customer=${id}`, "cust.invoices", "sales")}{see(`/work?show=all&customer=${id}`, "cust.work", "daily")}{see(`/data-pool?period=all&customer=${id}`, "cust.entries", "daily")}
      <a className="btn2" href={`#/invoices/new?customer=${id}`}>New invoice</a>
      {wa && <a className="btn2" href={wa} target="_blank" rel="noreferrer">WhatsApp balance</a>}
      <button className="btn2" onClick={() => window.print()}>Print / PDF</button>
    </>}>
      <Facts className="noprint" items={[[t("cust.dueNow"), <Money v={data.balance} />], [t("cust.opening"), <Money v={data.opening} />], [t("cust.closing"), <Money v={data.closing} />], [t("cust.openBills"), data.openItems.length]]} />
      <div className="noprint"><RangeFilter from={from} to={to} /></div>
      <div className="doc">
        <div className="doc-head">
          <div><div style={{ fontSize: 18, fontWeight: 700 }}>{s.businessName}</div><div className="small">{s.address}</div>{s.trn && <div className="small">TRN {s.trn}</div>}</div>
          <div style={{ textAlign: "right" }}><div className="doc-title">Statement of account</div><div>{fmtDate(data.from)} – {fmtDate(data.to)}</div></div>
        </div>
        <p><b>{data.customer.name}</b>{data.customer.phone && <><br />{data.customer.phone}</>}{data.customer.vatTrn && <><br />TRN {data.customer.vatTrn}</>}</p>
        <table>
          <thead><tr><th>Date</th><th>Ref</th><th>Detail</th><th className="r">Charges</th><th className="r">Payments</th><th className="r">Balance</th></tr></thead>
          <tbody>
            <tr><td colSpan={5}><i>Opening balance</i></td><td className="r"><Money v={data.opening} /></td></tr>
            {data.lines.map((l, i) => (
              <tr key={i}><td>{fmtDate(l.date)}</td><td>{l.ref}</td><td>{l.detail}</td><td className="r">{l.debit ? <Money v={l.debit} /> : ""}</td><td className="r">{l.credit ? <Money v={l.credit} /> : ""}</td><td className="r"><Money v={l.balance} /></td></tr>
            ))}
          </tbody>
          <tfoot><tr><td colSpan={3}>Closing balance</td><td className="r"><Money v={sum(data.lines, (l) => l.debit)} /></td><td className="r"><Money v={sum(data.lines, (l) => l.credit)} /></td><td className="r"><Money v={data.closing} /></td></tr></tfoot>
        </table>
        {data.openItems.length > 0 && <>
          <h3>Unpaid bills</h3>
          <Table rows={data.openItems} cols={[{ h: "No", c: (u) => u.number }, { h: "Date", c: (u) => <D v={u.date} /> }, { h: "Days", r: true, c: (u) => u.days }, { h: "Total", r: true, c: (u) => <Money v={u.total} /> }, { h: "Unpaid", r: true, c: (u) => <Money v={u.outstanding} />, total: (rs) => sum(rs, (x) => x.outstanding) }]} />
        </>}
        <p style={{ textAlign: "right", fontSize: 16 }}><b>Balance due now: {s.currency} {money(data.balance)}</b></p>
        {s.statementFooter && <p className="small muted">{s.statementFooter}</p>}
      </div>
    </Page>
  );
}

export function Receivables() {
  const { data, error } = useApi<{ id: string; name: string; phone: string; balance: number; d0_30: number; d31_60: number; d61_90: number; over90: number }[]>("/reports/receivables");
  return (
    <Page title="Receivables (who owes us)" actions={<button className="btn2" onClick={() => window.print()}>Print</button>}>
      {error && <ErrorBox error={error} />}
      <Card>
        <Table rows={data} onRow={(r) => (location.hash = `/customers/${r.id}`)} empty="Nobody owes you money." cols={[
          { h: "Customer", c: (r) => <b>{r.name}</b> }, { h: "Phone", c: (r) => r.phone },
          { h: "0–30 days", r: true, c: (r) => <Money v={r.d0_30} />, total: (rs) => sum(rs, (x) => x.d0_30) },
          { h: "31–60", r: true, c: (r) => <Money v={r.d31_60} />, total: (rs) => sum(rs, (x) => x.d31_60) },
          { h: "61–90", r: true, c: (r) => <Money v={r.d61_90} />, total: (rs) => sum(rs, (x) => x.d61_90) },
          { h: "Over 90", r: true, c: (r) => <Money v={r.over90} className={r.over90 > 0 ? "neg" : ""} />, total: (rs) => sum(rs, (x) => x.over90) },
          { h: "Total", r: true, c: (r) => <b><Money v={r.balance} /></b>, total: (rs) => sum(rs, (x) => x.balance) },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- agents ----------------
export function Agents() {
  const { data, error } = useApi<{ id: string; name: string; commissionSettlement: string; payable: number; receivable: number; net: number; entries: number; commission: number }[]>("/reports/agents");
  return (
    <Page title="Service agents" actions={<a className="btn2" href="#/lists/agents">Manage agents</a>}>
      {error && <ErrorBox error={error} />}
      <Card>
        <p className="muted small">Payable = what we owe the agent. Receivable = commission the agent owes us.</p>
        <Table rows={data} onRow={(r) => (location.hash = `/reports/agents/${r.id}`)} cols={[
          { h: "Agent", c: (r) => <b>{r.name}</b> }, { h: "Commission", c: (r) => r.commissionSettlement === "deferred" ? "Paid later" : "Deducted" },
          { h: "Entries", r: true, c: (r) => r.entries }, { h: "Commission earned", r: true, c: (r) => <Money v={r.commission} /> },
          { h: "We owe", r: true, c: (r) => <Money v={r.payable} />, total: (rs) => sum(rs, (x) => x.payable) },
          { h: "They owe", r: true, c: (r) => <Money v={r.receivable} />, total: (rs) => sum(rs, (x) => x.receivable) },
          { h: "Net", r: true, c: (r) => <Money v={r.net} />, total: (rs) => sum(rs, (x) => x.net) },
        ]} />
      </Card>
    </Page>
  );
}

export function AgentStatement({ id }: { id: string }) {
  const { from, to } = useRange();
  const { data, error } = useApi<{ agent: { name: string }; balance: { payable: number; receivable: number }; rows: { date: string; kind: string; reference: string; detail: string; amount: number; agentCommission: number; agentFee: number; payable: number; receivable: number; card: boolean }[] }>(`/reports/agents/${id}/statement${qs({ from, to })}`);
  return (
    <Page title={data ? `Agent — ${data.agent.name}` : "Agent"} actions={<button className="btn2" onClick={() => window.print()}>Print</button>}>
      {error && <ErrorBox error={error} />}
      {data && <>
        <div className="grid"><Stat label="We owe the agent" value={money(data.balance.payable)} tone="red" /><Stat label="Agent owes us" value={money(data.balance.receivable)} tone="green" /></div>
        <Card>
          <RangeFilter from={from} to={to} />
          <Table rows={data.rows} cols={[
            { h: "Date", c: (r) => <D v={r.date} /> }, { h: "Type", c: (r) => <>{r.kind}{r.card && <> <Badge text="agent card" /></>}</> }, { h: "Ref", c: (r) => r.reference }, { h: "Detail", c: (r) => r.detail },
            { h: "Govt fee", r: true, c: (r) => <Money v={r.amount} /> }, { h: "Commission", r: true, c: (r) => r.agentCommission ? <Money v={r.agentCommission} /> : "" },
            { h: "Payable +/−", r: true, c: (r) => <Money v={r.payable} />, total: (rs) => sum(rs, (x) => x.payable) },
            { h: "Receivable +/−", r: true, c: (r) => <Money v={r.receivable} />, total: (rs) => sum(rs, (x) => x.receivable) },
          ]} />
        </Card>
      </>}
    </Page>
  );
}

// ---------------- staff ----------------
type StaffRow = { id: string; name: string; status: string; entries: number; sales: number; serviceCharge: number; profit: number | null; cashHeld: number; advance: number };
export function StaffReport() {
  const { from, to } = useRange();
  const { can } = useAuth();
  const { data, error } = useApi<StaffRow[]>(`/reports/staff${qs({ from, to })}`);
  return (
    <Page title="Staff performance">
      {error && <ErrorBox error={error} />}
      <Card>
        <RangeFilter from={from} to={to} />
        <Table rows={data} cols={[
          { h: "Staff", c: (r) => <>{r.name}{r.status === "left" && <span className="muted"> (left)</span>}</> }, { h: "Entries", r: true, c: (r) => r.entries },
          { h: "Sales", r: true, c: (r) => <Money v={r.sales} />, total: (rs) => sum(rs, (x) => x.sales) },
          { h: "Service charge", r: true, c: (r) => <Money v={r.serviceCharge} />, total: (rs) => sum(rs, (x) => x.serviceCharge) },
          ...(can(...FINANCE) ? [{ h: "Profit", r: true, c: (r: StaffRow) => <Money v={r.profit ?? 0} />, total: (rs: StaffRow[]) => sum(rs, (x) => x.profit ?? 0) }] : []),
          { h: "Cash held", r: true, c: (r) => <Money v={r.cashHeld} /> }, { h: "Advance due", r: true, c: (r) => <Money v={r.advance} /> },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- profit & loss ----------------
interface Pl {
  from: string; to: string; income: { serviceCharge: number; discount: number; agentCommission: number; agentFee: number }; profit: number; unrecognized: number;
  referral: number; referralNotFinished: number; expenses: number; net: number; byService: { service: string; count: number; serviceCharge: number; profit: number }[];
  byCategory: { category: string; amount: number }[]; months: { month: string; profit: number; expenseTotal: number; referral: number; net: number }[];
}
export function ProfitLoss() {
  const { from, to } = useRange();
  const { data, error } = useApi<Pl>(`/reports/profit-loss${qs({ from, to })}`);
  return (
    <Page title="Profit & loss" actions={<button className="btn2" onClick={() => window.print()}>Print</button>}>
      {error && <ErrorBox error={error} />}
      <div className="noprint"><RangeFilter from={from} to={to} /></div>
      {data && <>
        <LookBack to={data.to} />
        <div className="grid">
          <Stat label="Gross profit (work done)" value={money(data.profit)} tone="green" sub={data.unrecognized ? `+ ${money(data.unrecognized)} on work not yet done` : undefined} />
          <Stat label="Staff / PRO commission" value={money(data.referral)} sub={data.referralNotFinished ? `${money(data.referralNotFinished)} of it on work not yet done` : undefined} />
          <Stat label="Expenses" value={money(data.expenses)} tone="red" />
          <Stat label="Net profit" value={money(data.net)} tone={data.net < 0 ? "red" : "green"} />
        </div>
        <div className="cols2">
          <Card title="Statement">
            <table><tbody>
              <tr><td>Service charges</td><td className="r"><Money v={data.income.serviceCharge} /></td></tr>
              <tr><td>Agent commission received</td><td className="r"><Money v={data.income.agentCommission} /></td></tr>
              <tr><td>Less: customer discounts</td><td className="r">−<Money v={data.income.discount} /></td></tr>
              <tr><td>Less: agent fees</td><td className="r">−<Money v={data.income.agentFee} /></td></tr>
              {data.unrecognized !== 0 && <tr><td>Less: work not completed yet</td><td className="r">−<Money v={data.unrecognized} /></td></tr>}
              <tr className="grand"><td><b>Gross profit</b></td><td className="r"><b><Money v={data.profit} /></b></td></tr>
              <tr><td>Less: staff / PRO commission</td><td className="r">−<Money v={data.referral} /></td></tr>
              {data.byCategory.map((c) => <tr key={c.category}><td>Less: {c.category}</td><td className="r">−<Money v={c.amount} /></td></tr>)}
              <tr className="grand"><td><b>Net profit</b></td><td className="r"><b><Money v={data.net} /></b></td></tr>
            </tbody></table>
          </Card>
          <Card title="By service">
            <Table rows={data.byService} cols={[{ h: "Service", c: (r) => r.service }, { h: "Count", r: true, c: (r) => r.count }, { h: "Service charge", r: true, c: (r) => <Money v={r.serviceCharge} /> }, { h: "Profit", r: true, c: (r) => <Money v={r.profit} />, total: (rs) => sum(rs, (x) => x.profit) }]} />
          </Card>
        </div>
        <Card title="Last 12 months">
          <Table rows={data.months} cols={[{ h: "Month", c: (m) => m.month }, { h: "Profit", r: true, c: (m) => <Money v={m.profit} /> }, { h: "Commission", r: true, c: (m) => <Money v={m.referral} /> }, { h: "Expenses", r: true, c: (m) => <Money v={m.expenseTotal} /> }, { h: "Net", r: true, c: (m) => <Money v={m.net} />, total: (rs) => sum(rs, (x) => x.net) }]} />
        </Card>
      </>}
    </Page>
  );
}

// ---------------- commission ----------------
interface CommRow { group: { id: string; name: string; to: string; type: string; perEntry: number; percent: number }; entries: number; earned: number; paid: number; due: number; rows: { date: string; txnNo: string; customer: string; application: string; amount: number }[] }
export function Commission() {
  const lk = useLookups();
  const { from, to } = useRange();
  const { data, error, reload } = useApi<CommRow[]>(`/reports/commission${qs({ from, to })}`);
  const [open, setOpen] = useState<string | null>(null);
  const [payFrom, setPayFrom] = useState("");
  return (
    <Page title="Staff / PRO commission" actions={<a className="btn2" href="#/lists/referral-groups">Commission groups</a>}>
      {error && <ErrorBox error={error} />}
      <Card>
        <RangeFilter from={from} to={to}>
          {lk && <select aria-label={t("ui.payFrom")} value={payFrom} onChange={(e) => setPayFrom(e.target.value)}><option value="">Pay from…</option>{lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select>}
        </RangeFilter>
        <Table rows={data} rowKey={(r) => r.group.id} cols={[
          { h: "Group", c: (r) => <button className="lnk" onClick={() => setOpen(open === r.group.id ? null : r.group.id)}>{r.group.name}</button> },
          { h: "Earned by", c: (r) => r.group.to }, { h: "Rule", c: (r) => r.group.type === "percent" ? `${r.group.percent}% of profit` : `${money(r.group.perEntry)} per entry` },
          { h: "Entries", r: true, c: (r) => r.entries }, { h: "Earned", r: true, c: (r) => <Money v={r.earned} />, total: (rs) => sum(rs, (x) => x.earned) },
          { h: "Paid", r: true, c: (r) => <Money v={r.paid} /> }, { h: "Due", r: true, c: (r) => <Money v={r.due} />, total: (rs) => sum(rs, (x) => x.due) },
          { h: "", c: (r) => r.due > 0 && <button className="btn2 sm" disabled={!payFrom} title={payFrom ? "" : "Choose 'Pay from' first"} onClick={() => act(() => api.post("/reports/commission/pay", { groupId: r.group.id, from, to, paidFrom: payFrom, date: todayStr(), amount: r.due }), "Commission paid.").then(reload)}>Pay {money(r.due)}</button> },
        ]} />
      </Card>
      {data?.filter((r) => r.group.id === open).map((r) => (
        <Card key={r.group.id} title={`${r.group.name} — entries`}>
          <Table rows={r.rows} cols={[{ h: "Date", c: (x) => <D v={x.date} /> }, { h: "No", c: (x) => x.txnNo }, { h: "Customer", c: (x) => x.customer }, { h: "Service", c: (x) => x.application }, { h: "Commission", r: true, c: (x) => <Money v={x.amount} />, total: (rs) => sum(rs, (y) => y.amount) }]} />
        </Card>
      ))}
    </Page>
  );
}

// ---------------- expiry ----------------
export function Expiry() {
  const { query } = useRoute();
  const days = query.get("days") ?? "60";
  const { data, error } = useApi<{ group: string; owner: string; link: string; document: string; number: string; expiry: string; phone: string; days: number }[]>(`/reports/expiry?days=${days}`);
  return (
    <Page title="Expiry" actions={<button className="btn2" onClick={() => window.print()}>Print</button>}>
      {error && <ErrorBox error={error} />}
      <Card>
        <div className="row filters noprint">Show documents expiring within
          <select aria-label={t("ui.days")} value={days} onChange={(e) => setQuery({ days: e.target.value })}>{["7", "15", "30", "60", "90", "180", "365"].map((d) => <option key={d} value={d}>{d} days</option>)}</select>
          (expired ones are always shown)
        </div>
        <Table rows={data} cols={[
          { h: "Expiry", c: (r) => <D v={r.expiry} /> },
          { h: "Days", r: true, c: (r) => <Badge text={r.days < 0 ? `${-r.days} ago` : `${r.days}`} tone={r.days < 0 ? "red" : r.days <= 15 ? "amber" : "blue"} /> },
          { h: "Group", c: (r) => r.group }, { h: "Owner", c: (r) => r.link ? <a href={"#" + r.link}>{r.owner}</a> : r.owner },
          { h: "Document", c: (r) => r.document }, { h: "Number", c: (r) => r.number },
          { h: "Phone", c: (r) => r.phone && <a href={`https://wa.me/${r.phone.replace(/\D/g, "")}`} target="_blank" rel="noreferrer">{r.phone}</a> },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- partners ----------------
export function Partners() {
  const { from, to } = useRange(todayStr().slice(0, 5) + "01-01");
  const { data, error } = useApi<{ net: number; partners: { id: string; name: string; share: number; profitShare: number; invested: number; withdrawn: number; balance: number }[] }>(`/reports/partners${qs({ from, to })}`);
  return (
    <Page title="Partners" actions={<a className="btn2" href="#/lists/owners">Manage partners</a>}>
      {error && <ErrorBox error={error} />}
      <Card>
        <RangeFilter from={from} to={to} />
        {data && <>
          <LookBack to={to} />
          <p>Net profit for the period: <b>{money(data.net)}</b></p>
          <Table rows={data.partners} cols={[
            { h: "Partner", c: (p) => p.name }, { h: "Share", r: true, c: (p) => `${p.share}` },
            { h: "Profit share", r: true, c: (p) => <Money v={p.profitShare} />, total: (rs) => sum(rs, (x) => x.profitShare) },
            { h: "Put in", r: true, c: (p) => <Money v={p.invested} /> }, { h: "Taken out", r: true, c: (p) => <Money v={p.withdrawn} /> },
            { h: "Capital balance", r: true, c: (p) => <b><Money v={p.balance} /></b>, total: (rs) => sum(rs, (x) => x.balance) },
          ]} />
        </>}
      </Card>
    </Page>
  );
}

// ---------------- VAT ----------------
interface VatData {
  period: { start: string; end: string; due: string; label: string }; output: number; taxable: number; input: number; net: number;
  sales: { date: string; txnNo: string; customer: string; taxable: number; vat: number }[];
  purchases: { date: string; category: string; supplierTrn: string; supplierBillNo: string; net: number; vat: number }[];
  filed: { filedOn: string | null; paidOn: string | null; reference: string } | null;
}
export function Vat() {
  const lk = useLookups();
  const { query } = useRoute();
  const date = query.get("date") ?? todayStr();
  const { data, error, reload } = useApi<VatData>(`/vat?date=${date}`);
  const [f, setF] = useState({ filedOn: todayStr(), paidOn: "", reference: "", payFrom: "" });
  const shift = (months: number) => { const d = new Date(date); d.setMonth(d.getMonth() + months); setQuery({ date: d.toISOString().slice(0, 10) }); };
  return (
    <Page title="VAT" actions={<><button className="btn2" onClick={() => shift(-3)}>◀ Previous quarter</button><button className="btn2" onClick={() => shift(3)}>Next quarter ▶</button><button className="btn2" onClick={() => window.print()}>Print</button></>}>
      {error && <ErrorBox error={error} />}
      {data && <>
        <h2 style={{ marginBottom: 10 }}>{data.period.label} <span className="muted small">· return due {fmtDate(data.period.due)}</span> {data.filed?.filedOn && <Badge text={`Filed ${fmtDate(data.filed.filedOn)}`} tone="green" />}</h2>
        <LookBack to={data.period.end} />
        <div className="grid">
          <Stat label="Taxable sales (service charge)" value={money(data.taxable)} />
          <Stat label="Output VAT" value={money(data.output)} />
          <Stat label="Input VAT (expenses)" value={money(data.input)} />
          <Stat label={data.net >= 0 ? "VAT payable" : "VAT refundable"} value={money(Math.abs(data.net))} tone={data.net >= 0 ? "red" : "green"} />
        </div>
        <Card title="Mark as filed / paid" className="noprint">
          <form className="form g4" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post("/vat/returns", { periodStart: data.period.start, periodEnd: data.period.end, filedOn: f.filedOn || null, paidOn: f.paidOn || null, reference: f.reference, payFrom: f.payFrom || null }), "VAT return saved.")) reload(); }}>
            <label>Filed on<input type="date" value={f.filedOn} onChange={(e) => setF({ ...f, filedOn: e.target.value })} /></label>
            <label>FTA reference<input value={f.reference} onChange={(e) => setF({ ...f, reference: e.target.value })} /></label>
            <label>Paid on<input type="date" value={f.paidOn} onChange={(e) => setF({ ...f, paidOn: e.target.value })} /></label>
            {f.paidOn && lk && <label>Paid from<select value={f.payFrom} onChange={(e) => setF({ ...f, payFrom: e.target.value })}><option value="">(don't record payment)</option>{lk.cashBooks.filter((c) => !c.archived && c.type === "debit").map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></label>}
            <div className="wide"><button className="btn">Save</button></div>
          </form>
        </Card>
        <div className="cols2">
          <Card title="Sales with VAT"><Table rows={data.sales} cols={[{ h: "Date", c: (r) => <D v={r.date} /> }, { h: "No", c: (r) => r.txnNo }, { h: "Customer", c: (r) => r.customer }, { h: "Taxable", r: true, c: (r) => <Money v={r.taxable} />, total: (rs) => sum(rs, (x) => x.taxable) }, { h: "VAT", r: true, c: (r) => <Money v={r.vat} />, total: (rs) => sum(rs, (x) => x.vat) }]} /></Card>
          <Card title="Purchases with VAT"><Table rows={data.purchases} cols={[{ h: "Date", c: (r) => <D v={r.date} /> }, { h: "Category", c: (r) => r.category }, { h: "Supplier TRN", c: (r) => r.supplierTrn }, { h: "Net", r: true, c: (r) => <Money v={r.net} /> }, { h: "VAT", r: true, c: (r) => <Money v={r.vat} />, total: (rs) => sum(rs, (x) => x.vat) }]} /></Card>
        </div>
      </>}
      {!data && !error && <Loading />}
    </Page>
  );
}
