import { useState, type ReactNode } from "react";
import { api } from "../api";
import { act, daysUntil, fmtDate, invalidateLookups, money, nameIn, setQuery, todayStr, useApi, useLookups, useRoute, type Lookups } from "../lib";
import { Badge, Card, ConfirmButton, D, ErrorBox, Loading, Money, Page, RecordForm, Table, Tabs, kv, opts, type Col, type FieldSpec } from "../ui";
import { Scans, type ScanOwner } from "../files";
import { ArchiveButton } from "./Lists";

type Row = Record<string, unknown> & { id: string };

/** Add / edit / delete block for one table, used across office & documents. */
function CrudBlock({ title, path, fields, cols, defaults, actions, filter, noun = "item", scans, archive }: {
  title: string; path: string; fields: FieldSpec[]; cols: Col<Row>[]; defaults?: Record<string, unknown>;
  actions?: (r: Row, reload: () => void) => ReactNode; filter?: (r: Row) => boolean; noun?: string; scans?: ScanOwner; archive?: boolean;
}) {
  const { data, error, reload } = useApi<Row[]>(path);
  const [editing, setEditing] = useState<Row | "new" | null>(null);
  const [scanFor, setScanFor] = useState<string | null>(null);
  const [old, setOld] = useState(false);
  const rows = data?.filter((r) => (!filter || filter(r)) && (!archive || old || !r.archivedAt));
  return (
    <Card title={title} actions={!editing && <button className="btn sm" onClick={() => setEditing("new")}>Add {noun}</button>}>
      {error && <ErrorBox error={error} />}
      {editing && (
        <div className="card" style={{ background: "#fafbfc" }}>
          <RecordForm key={editing === "new" ? "new" : editing.id} fields={fields} initial={editing === "new" ? { ...(defaults ?? {}) } : { ...editing }} onCancel={() => setEditing(null)}
            onSubmit={async (v) => { if (await act(() => (editing === "new" ? api.post(path, v) : api.put(`${path}/${editing.id}`, v)), "Saved.")) { setEditing(null); reload(); } }} />
        </div>
      )}
      {scans && scanFor && <Scans ownerType={scans} ownerId={scanFor} onClose={() => setScanFor(null)} />}
      <Table rows={rows} rowKey={(r) => r.id} onRow={(r) => { if (!r.archivedAt) setEditing(r); }} cols={[
        ...cols,
        { h: "", c: (r) => <span className="row" onClick={(e) => e.stopPropagation()}>{actions?.(r, reload)}{scans && <button className="lnk" onClick={() => setScanFor(r.id)}>Scans</button>}{archive && <ArchiveButton path={path} row={r} done={() => { void reload(); invalidateLookups(); }} />}<ConfirmButton label="Delete" confirm={`Delete this ${noun}?`} onClick={() => act(() => api.del(`${path}/${r.id}`), "Deleted.").then(reload)} /></span> },
      ]} />
      {archive && <label className="check small"><input type="checkbox" checked={old} onChange={(e) => setOld(e.target.checked)} /> Show archived</label>}
    </Card>
  );
}

const expiryBadge = (d: string | null | undefined, warn = 30) => {
  const n = daysUntil(d);
  if (n === null) return null;
  return <Badge text={n < 0 ? `Expired ${-n}d ago` : `${n} days`} tone={n < 0 ? "red" : n <= warn ? "amber" : "green"} />;
};
const banks = (lk: Lookups) => lk.cashBooks.filter((c) => !c.archived && c.type === "debit" && !c.isCustomerCard && !c.isServiceAgentCard);
const ask = (q: string, def = "") => window.prompt(q, def);

// ---------------- office admin ----------------
export function Office() {
  const lk = useLookups();
  const { query } = useRoute();
  const tab = query.get("tab") ?? "overview";
  if (!lk) return <Page title="Office admin"><Loading /></Page>;
  return (
    <Page title="Office admin">
      <Tabs value={tab} onChange={(v) => setQuery({ tab: v })} tabs={[["overview", "Due soon"], ["docs", "Licences & documents"], ["rent", "Rent"], ["bills", "Bills"], ["chqin", "Cheques received"], ["chqout", "Cheques issued"]]} />
      {tab === "overview" && <Overview />}
      {tab === "docs" && <CrudBlock title="Office licences & documents" path="/office-documents" noun="document" scans="office-document"
        fields={[{ k: "docType", l: "Document", req: true }, { k: "number", l: "Number" }, { k: "authority", l: "Authority" }, { k: "issueDate", l: "Issue date", t: "date" }, { k: "expiryDate", l: "Expiry date", t: "date" }, { k: "renewalCost", l: "Usual renewal cost", t: "number" }, { k: "remindDays", l: "Remind days before", t: "number", step: "1" }, { k: "note", l: "Note" }, { k: "archived", l: "Archived", t: "check" }]}
        defaults={{ docType: "Trade licence", remindDays: 30, renewalCost: 0 }}
        cols={[{ h: "Document", c: (r) => <b>{String(r.docType)}</b> }, { h: "Number", c: (r) => String(r.number ?? "") }, { h: "Authority", c: (r) => String(r.authority ?? "") }, { h: "Expiry", c: (r) => <>{fmtDate(r.expiryDate as string)} {expiryBadge(r.expiryDate as string, Number(r.remindDays))}</> }]}
        actions={(r, reload) => <button className="lnk" onClick={async () => {
          const newExpiry = ask("New expiry date (yyyy-mm-dd)?", ""); if (!newExpiry) return;
          const cost = Number(ask("Renewal cost?", String(r.renewalCost ?? 0)) ?? 0);
          const paidFrom = cost > 0 ? pickBank(lk) : null; if (cost > 0 && !paidFrom) return;
          await act(() => api.post(`/office/documents/${r.id}/renew`, { renewedOn: todayStr(), newExpiry, cost, paidFrom }), "Renewed."); reload();
        }}>Renew</button>} />}
      {tab === "rent" && <CrudBlock title="Rent contracts" path="/rents" noun="contract"
        fields={[{ k: "property", l: "Property", req: true }, { k: "landlord", l: "Landlord" }, { k: "ejariNo", l: "Ejari no" }, { k: "annualRent", l: "Annual rent", t: "number" }, { k: "startDate", l: "Start", t: "date", req: true }, { k: "endDate", l: "End", t: "date", req: true }, { k: "chequesCount", l: "Number of cheques", t: "number", step: "1" }, { k: "securityDeposit", l: "Security deposit", t: "number" }, { k: "remindDays", l: "Remind days before end", t: "number", step: "1" }, { k: "note", l: "Note" }, { k: "archived", l: "Archived", t: "check" }]}
        defaults={{ chequesCount: 4, remindDays: 60, startDate: todayStr() }}
        filter={(r) => !r.archived}
        cols={[{ h: "Property", c: (r) => <b>{String(r.property)}</b> }, { h: "Landlord", c: (r) => String(r.landlord ?? "") }, { h: "Rent / year", r: true, c: (r) => <Money v={Number(r.annualRent)} /> }, { h: "Period", c: (r) => `${fmtDate(r.startDate as string)} – ${fmtDate(r.endDate as string)}` }, { h: "Ends", c: (r) => expiryBadge(r.endDate as string, Number(r.remindDays)) }]}
        actions={(r, reload) => <>
          <button className="lnk" onClick={async () => { const cb = pickBank(lk); if (!cb) return; const no = ask("First cheque number?", "000001"); if (!no) return; const first = ask("First cheque date (yyyy-mm-dd)?", String(r.startDate)); if (!first) return; await act(() => api.post(`/office/rents/${r.id}/cheques`, { cashBookId: cb, firstChequeNo: no, firstDate: first }), "Rent cheques created — see Cheques issued."); reload(); }}>Create cheques</button>
          <button className="lnk" onClick={async () => { const start = ask("New start date?", String(r.endDate)); if (!start) return; const end = ask("New end date?"); if (!end) return; const rent = Number(ask("New annual rent?", String(r.annualRent)) ?? 0); await act(() => api.post(`/office/rents/${r.id}/renew`, { newStart: start, newEnd: end, annualRent: rent }), "Contract renewed."); reload(); }}>Renew</button>
        </>} />}
      {tab === "bills" && <CrudBlock title="Recurring bills" path="/bills" noun="bill"
        fields={[{ k: "name", l: "Bill", req: true }, { k: "provider", l: "Provider" }, { k: "accountNo", l: "Account no" }, { k: "category", l: "Expense category", t: "select", o: kv(...lk.settings.expenseCategories), req: true }, { k: "amount", l: "Usual amount", t: "number" }, { k: "frequency", l: "Every", t: "select", o: [["monthly", "Month"], ["quarterly", "Quarter"], ["half_yearly", "6 months"], ["yearly", "Year"]], req: true }, { k: "nextDue", l: "Next due", t: "date", req: true }, { k: "remindDays", l: "Remind days before", t: "number", step: "1" }, { k: "cashBookId", l: "Usually paid from", t: "select", o: opts(banks(lk)) }, { k: "note", l: "Note" }, { k: "archived", l: "Archived", t: "check" }]}
        defaults={{ category: "Utilities", frequency: "monthly", nextDue: todayStr(), remindDays: 3, amount: 0 }}
        filter={(r) => !r.archived}
        cols={[{ h: "Bill", c: (r) => <b>{String(r.name)}</b> }, { h: "Provider", c: (r) => String(r.provider ?? "") }, { h: "Amount", r: true, c: (r) => <Money v={Number(r.amount)} /> }, { h: "Next due", c: (r) => <>{fmtDate(r.nextDue as string)} {expiryBadge(r.nextDue as string, Number(r.remindDays))}</> }]}
        actions={(r, reload) => <button className="btn2 sm" onClick={async () => {
          const amount = Number(ask(`Amount paid for ${r.name}?`, String(r.amount)) ?? 0); if (!amount) return;
          const from = (r.cashBookId as string) || pickBank(lk); if (!from) return;
          const vat = Number(ask("VAT included in this bill?", "0") ?? 0);
          await act(() => api.post(`/office/bills/${r.id}/pay`, { date: todayStr(), amount, paidFrom: from, vatAmount: vat }), "Bill paid — next due date moved on."); reload();
        }}>Pay</button>} />}
      {tab === "chqin" && <ChequesIn lk={lk} />}
      {tab === "chqout" && <ChequesOut lk={lk} />}
    </Page>
  );
}
function pickBank(lk: Lookups): string | null {
  const list = banks(lk);
  const ans = window.prompt("Which account? Type the number:\n" + list.map((c, i) => `${i + 1}. ${c.name}`).join("\n"), "1");
  const c = list[Number(ans) - 1];
  return c?.id ?? null;
}

function Overview() {
  const { data, error } = useApi<{
    documents: Row[]; bills: Row[]; rents: Row[];
    chequesIn: { cheque: Row; customer: string }[]; chequesOut: { cheque: Row; from: string; balance: number }[];
  }>("/office/overview");
  if (error) return <ErrorBox error={error} />;
  if (!data) return <Loading />;
  return (
    <div className="cols2">
      <Card title="Documents due"><Table rows={data.documents} empty="None." cols={[{ h: "Document", c: (r) => String(r.docType) }, { h: "Expiry", c: (r) => <>{fmtDate(r.expiryDate as string)} {expiryBadge(r.expiryDate as string)}</> }]} /></Card>
      <Card title="Bills due"><Table rows={data.bills} empty="None." cols={[{ h: "Bill", c: (r) => String(r.name) }, { h: "Due", c: (r) => <>{fmtDate(r.nextDue as string)} {expiryBadge(r.nextDue as string, 3)}</> }, { h: "Amount", r: true, c: (r) => <Money v={Number(r.amount)} /> }]} /></Card>
      <Card title="Rent ending"><Table rows={data.rents} empty="None." cols={[{ h: "Property", c: (r) => String(r.property) }, { h: "Ends", c: (r) => <>{fmtDate(r.endDate as string)} {expiryBadge(r.endDate as string, 60)}</> }]} /></Card>
      <Card title="Cheques to deposit (next 30 days)"><Table rows={data.chequesIn} empty="None." cols={[{ h: "Date", c: (r) => <D v={r.cheque.chequeDate as string} /> }, { h: "Customer", c: (r) => r.customer }, { h: "Cheque", c: (r) => String(r.cheque.chequeNo) }, { h: "Amount", r: true, c: (r) => <Money v={Number(r.cheque.amount)} /> }]} /></Card>
      <Card title="Our cheques clearing (next 30 days)"><Table rows={data.chequesOut} empty="None." cols={[{ h: "Date", c: (r) => <D v={r.cheque.chequeDate as string} /> }, { h: "Payee", c: (r) => String(r.cheque.payee) }, { h: "From", c: (r) => r.from }, { h: "Amount", r: true, c: (r) => <Money v={Number(r.cheque.amount)} /> }, { h: "Balance now", r: true, c: (r) => <Money v={r.balance} className={r.balance < Number(r.cheque.amount) ? "neg" : ""} /> }]} /></Card>
    </div>
  );
}

const chqTone = (s: string) => (s === "cleared" ? "green" : s === "bounced" ? "red" : s === "deposited" ? "blue" : s === "in_hand" || s === "issued" ? "amber" : "grey") as "green";

function ChequesIn({ lk }: { lk: Lookups }) {
  return <CrudBlock title="Cheques received from customers" path="/cheques-in" noun="cheque"
    fields={[{ k: "customerId", l: "Customer", t: "select", o: opts(lk.customers), req: true }, { k: "chequeNo", l: "Cheque no", req: true }, { k: "bank", l: "Bank" }, { k: "amount", l: "Amount", t: "number", req: true }, { k: "chequeDate", l: "Cheque date", t: "date", req: true }, { k: "receivedOn", l: "Received on", t: "date", req: true }, { k: "forInvoices", l: "For invoices" }, { k: "note", l: "Note" }]}
    defaults={{ receivedOn: todayStr(), chequeDate: todayStr(), status: "in_hand" }}
    cols={[{ h: "Cheque date", c: (r) => <D v={r.chequeDate as string} /> }, { h: "Customer", c: (r) => nameIn(lk.customers, r.customerId as string) }, { h: "Cheque", c: (r) => `${r.chequeNo} ${r.bank ?? ""}` }, { h: "Amount", r: true, c: (r) => <Money v={Number(r.amount)} /> }, { h: "Status", c: (r) => <Badge text={String(r.status).replace("_", " ")} tone={chqTone(String(r.status))} /> }]}
    actions={(r, reload) => {
      const go = (path: string, body: unknown, ok: string) => act(() => api.post(`/office/cheques-in/${r.id}/${path}`, body), ok).then(reload);
      const st = String(r.status);
      return <>
        {(st === "in_hand" || st === "bounced") && <button className="lnk" onClick={() => { const cb = pickBank(lk); if (cb) go("deposit", { date: todayStr(), cashBookId: cb }, "Deposited."); }}>Deposit</button>}
        {st === "deposited" && <button className="lnk" onClick={() => go("clear", { date: todayStr() }, "Cleared — payment recorded.")}>Cleared</button>}
        {(st === "deposited" || st === "cleared") && <button className="lnk red" onClick={() => { const reason = ask("Bounce reason?"); if (reason !== null) go("bounce", { date: todayStr(), reason }, "Marked as bounced — payment removed."); }}>Bounced</button>}
        {(st === "in_hand" || st === "bounced") && <button className="lnk" onClick={() => go("return", {}, "Returned to customer.")}>Return</button>}
      </>;
    }} />;
}

function ChequesOut({ lk }: { lk: Lookups }) {
  return <CrudBlock title="Cheques we issued" path="/cheques-out" noun="cheque"
    fields={[{ k: "cashBookId", l: "From account", t: "select", o: opts(banks(lk)), req: true }, { k: "chequeNo", l: "Cheque no", req: true }, { k: "payee", l: "Payee", req: true }, { k: "amount", l: "Amount", t: "number", req: true }, { k: "chequeDate", l: "Cheque date", t: "date", req: true }, { k: "purpose", l: "Purpose", t: "select", o: kv("Rent", "Salary", "Utilities", "Supplier", "Other"), req: true }, { k: "note", l: "Note" }]}
    defaults={{ chequeDate: todayStr(), purpose: "Other", status: "issued" }}
    cols={[{ h: "Cheque date", c: (r) => <D v={r.chequeDate as string} /> }, { h: "Payee", c: (r) => String(r.payee) }, { h: "From", c: (r) => nameIn(lk.cashBooks, r.cashBookId as string) }, { h: "Cheque", c: (r) => String(r.chequeNo) }, { h: "Amount", r: true, c: (r) => <Money v={Number(r.amount)} /> }, { h: "Status", c: (r) => <Badge text={String(r.status)} tone={chqTone(String(r.status))} /> }]}
    actions={(r, reload) => {
      const go = (path: string, ok: string) => act(() => api.post(`/office/cheques-out/${r.id}/${path}`, { date: todayStr() }), ok).then(reload);
      const st = String(r.status);
      return <>
        {(st === "issued" || st === "bounced") && <button className="lnk" onClick={() => go("clear", `Cleared — ${money(Number(r.amount))} taken from the account as an expense.`)}>Cleared</button>}
        {(st === "issued" || st === "cleared") && <button className="lnk red" onClick={() => go("bounce", "Marked as bounced.")}>Bounced</button>}
        {st === "issued" && <button className="lnk" onClick={() => go("cancel", "Cancelled.")}>Cancel</button>}
      </>;
    }} />;
}

// ---------------- customer companies, employees & their documents ----------------
function DocsBlock({ ownerType, ownerId, types }: { ownerType: "company" | "employee"; ownerId: string; types: string[] }) {
  return <CrudBlock title="Documents" path="/entity-documents" noun="document" scans="entity-document" filter={(r) => r.ownerType === ownerType && r.ownerId === ownerId}
    fields={[{ k: "type", l: "Document", t: "select", o: kv(...types), req: true }, { k: "customName", l: "Name (if Other)" }, { k: "docNumber", l: "Number" }, { k: "issueDate", l: "Issue date", t: "date" }, { k: "expiryDate", l: "Expiry date", t: "date" }, { k: "notes", l: "Notes" }]}
    defaults={{ ownerType, ownerId, type: types[0] }}
    cols={[{ h: "Document", c: (r) => <>{String(r.type === "Other" && r.customName ? r.customName : r.type)} {r.archived ? <Badge text="Archived" /> : null}</> }, { h: "Number", c: (r) => String(r.docNumber ?? "") }, { h: "Expiry", c: (r) => <>{fmtDate(r.expiryDate as string)} {!r.archived && expiryBadge(r.expiryDate as string)}</> }]}
    actions={(r, reload) => <button className="lnk" onClick={() => act(() => api.post(`/entity-documents/${r.id}/archive`, { reason: r.archived ? "" : ask("Why archive? (e.g. cancelled, renewed)") ?? "" }), r.archived ? "Restored." : "Archived.").then(reload)}>{r.archived ? "Restore" : "Archive"}</button>} />;
}

export function Companies() {
  const lk = useLookups();
  const { query } = useRoute();
  const sel = query.get("id");
  const list = useApi<Row[]>("/companies");
  if (!lk) return <Page title="Companies"><Loading /></Page>;
  const company = list.data?.find((c) => c.id === sel);
  return (
    <Page title={company ? String(company.name) : "Companies"} actions={company && <button className="btn2" onClick={() => setQuery({ id: null })}>All companies</button>}>
      {!company && <CrudBlock title="Customer companies" path="/companies" noun="company" archive
        fields={[{ k: "name", l: "Company name", req: true }, { k: "customerId", l: "Linked customer", t: "select", o: opts(lk.customers) }, { k: "note", l: "Note" }]}
        cols={[{ h: "Company", c: (r) => <b>{String(r.name)}</b> }, { h: "Customer", c: (r) => nameIn(lk.customers, r.customerId as string) }]}
        actions={(r) => <button className="lnk" onClick={() => setQuery({ id: r.id })}>Open</button>} />}
      {company && <>
        <DocsBlock ownerType="company" ownerId={company.id} types={lk.settings.companyDocTypes} />
        <CrudBlock title="Employees" path="/company-employees" noun="employee" archive filter={(r) => r.companyId === company.id}
          fields={[{ k: "name", l: "Name", req: true }, { k: "phone", l: "Phone" }, { k: "nationality", l: "Nationality" }]} defaults={{ companyId: company.id }}
          cols={[{ h: "Employee", c: (r) => <a href={`#/employees?id=${r.id}`} onClick={(e) => e.stopPropagation()}>{String(r.name)}</a> }, { h: "Phone", c: (r) => String(r.phone ?? "") }, { h: "Nationality", c: (r) => String(r.nationality ?? "") }]} />
      </>}
    </Page>
  );
}

export function Employees() {
  const lk = useLookups();
  const { query } = useRoute();
  const sel = query.get("id");
  const list = useApi<Row[]>("/company-employees");
  if (!lk) return <Page title="Employees"><Loading /></Page>;
  const emp = list.data?.find((c) => c.id === sel);
  return (
    <Page title={emp ? String(emp.name) : "Employees"} actions={emp && <button className="btn2" onClick={() => setQuery({ id: null })}>All employees</button>}>
      {!emp && <CrudBlock title="Employees of customer companies" path="/company-employees" noun="employee" archive scans="company-employee"
        fields={[{ k: "name", l: "Name", req: true }, { k: "companyId", l: "Company", t: "select", o: opts(lk.companies), req: true }, { k: "phone", l: "Phone" }, { k: "nationality", l: "Nationality" }]}
        cols={[{ h: "Employee", c: (r) => <b>{String(r.name)}</b> }, { h: "Company", c: (r) => nameIn(lk.companies, r.companyId as string) }, { h: "Phone", c: (r) => String(r.phone ?? "") }]}
        actions={(r) => <button className="lnk" onClick={() => setQuery({ id: r.id })}>Documents</button>} />}
      {emp && <><p className="muted">Company: {nameIn(lk.companies, emp.companyId as string)}</p><DocsBlock ownerType="employee" ownerId={emp.id} types={lk.settings.employeeDocTypes} /></>}
    </Page>
  );
}

export function Tracker() {
  const lk = useLookups();
  const [showReturned, setShowReturned] = useState(false);
  if (!lk) return <Page title="Document tracker"><Loading /></Page>;
  return (
    <Page title="Document tracker" actions={<label className="check"><input type="checkbox" checked={showReturned} onChange={(e) => setShowReturned(e.target.checked)} /> Show returned</label>}>
      <p className="muted">Originals the office is holding (passports, Emirates IDs…) and who has them right now.</p>
      <CrudBlock title="Documents held" path="/tracked-documents" noun="document" scans="tracked-document" filter={(r) => showReturned || !r.returned}
        fields={[{ k: "docType", l: "Document", t: "select", o: kv(...lk.settings.trackerDocTypes), req: true }, { k: "ownerName", l: "Owner (whose document)", req: true }, { k: "docNumber", l: "Number" }, { k: "receivedOn", l: "Received on", t: "date", req: true }, { k: "holderType", l: "Now with", t: "select", o: kv(...lk.settings.trackerHolderTypes), req: true }, { k: "holderName", l: "Holder name", req: true }, { k: "note", l: "Note" }]}
        defaults={{ receivedOn: todayStr(), holderType: "Office", holderName: "Office safe", docType: lk.settings.trackerDocTypes[0] }}
        cols={[{ h: "Document", c: (r) => <b>{String(r.docType)}</b> }, { h: "Owner", c: (r) => String(r.ownerName) }, { h: "Number", c: (r) => String(r.docNumber ?? "") }, { h: "Received", c: (r) => <D v={r.receivedOn as string} /> },
          { h: "Now with", c: (r) => r.returned ? <Badge text={`Returned ${fmtDate(r.returnedOn as string)}`} tone="green" /> : <>{String(r.holderName)} <span className="muted small">({String(r.holderType)})</span></> },
          { h: "History", c: (r) => <span className="small muted">{((r.moves as { date: string; holder: string }[]) ?? []).map((m) => `${fmtDate(m.date)} ${m.holder}`).join(" → ")}</span> }]}
        actions={(r, reload) => !r.returned && <>
          <button className="lnk" onClick={() => { const holder = ask("Give to whom?"); if (!holder) return; const type = ask(`Holder type (${lk.settings.trackerHolderTypes.join(", ")})?`, "Staff") ?? "Staff"; act(() => api.post(`/tracked-documents/${r.id}/move`, { holder, holderType: type }), "Moved.").then(reload); }}>Move</button>
          <button className="lnk" onClick={() => act(() => api.post(`/tracked-documents/${r.id}/return`), "Returned to owner.").then(reload)}>Returned</button>
        </>} />
    </Page>
  );
}
