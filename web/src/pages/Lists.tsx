/* Generic add / edit / delete screens for the simple tables, driven by field specs. */
import { useState, type ReactNode } from "react";
import { api } from "../api";
import { FINANCE, MANAGERS, toastErr, act, fmtDate, go, invalidateLookups, money, nameIn, serviceNames, todayStr, useApi, useAuth, useLookups, useRoute, type Lookups } from "../lib";
import { Badge, Card, ConfirmButton, ErrorBox, Loading, Money, Page, RecordForm, Table, kv, opts, type Col, type FieldSpec } from "../ui";
import { Scans, type ScanOwner } from "../files";

type Row = Record<string, unknown> & { id: string };
interface Spec {
  title: string; api: string; noun: string;
  fields: (lk: Lookups) => FieldSpec[];
  cols: (lk: Lookups) => Col<Row>[];
  defaults?: (lk: Lookups) => Record<string, unknown>;
  canWrite?: (can: (...r: ("owner" | "manager" | "cfo" | "accountant" | "staff" | "pro")[]) => boolean) => boolean;
  extra?: (row: Row, reload: () => void) => ReactNode;
  refreshLookups?: boolean;
  /** rows are archived instead of deleted once they are used */
  archive?: boolean;
  /** shows a Scans button per row (passport / visa / EID copies) */
  scans?: ScanOwner;
}
const s = (k: string) => (r: Row) => String(r[k] ?? "");
const m = (k: string) => (r: Row) => <Money v={Number(r[k] ?? 0)} />;
const d = (k: string) => (r: Row) => fmtDate(r[k] as string);

export const STAFF_FIELDS = (lk: Lookups): FieldSpec[] => [
  { k: "name", l: "Name", req: true }, { k: "designation", l: "Designation" },
  { k: "departmentId", l: "Department", t: "select", o: opts(lk.departments) }, { k: "nationality", l: "Nationality" },
  { k: "phone", l: "Phone" }, { k: "email", l: "Email", t: "email" }, { k: "dateOfBirth", l: "Date of birth", t: "date" },
  { k: "joiningDate", l: "Joining date", t: "date" }, { k: "status", l: "Status", t: "select", o: kv("active", "left"), req: true },
  { k: "leavingDate", l: "Leaving date", t: "date" }, { k: "leavingReason", l: "Leaving reason" },
  { k: "passportNo", l: "Passport no" }, { k: "passportExpiry", l: "Passport expiry", t: "date" },
  { k: "visaNo", l: "Visa no" }, { k: "visaExpiry", l: "Visa expiry", t: "date" },
  { k: "emiratesId", l: "Emirates ID" }, { k: "emiratesIdExpiry", l: "EID expiry", t: "date" },
  { k: "labourCardNo", l: "Labour card no" }, { k: "labourCardExpiry", l: "Labour card expiry", t: "date" }, { k: "insuranceExpiry", l: "Insurance expiry", t: "date" },
  { k: "basic", l: "Basic salary", t: "number" }, { k: "housing", l: "Housing", t: "number" }, { k: "transport", l: "Transport", t: "number" },
  { k: "food", l: "Food", t: "number" }, { k: "otherAllowance", l: "Other allowance", t: "number" }, { k: "otherAllowanceLabel", l: "Other allowance name" },
  { k: "payMethod", l: "Salary paid by", t: "select", o: [["cash", "Cash"], ["bank", "Bank transfer"], ["wps", "WPS"]], req: true },
  { k: "bankName", l: "Bank" }, { k: "iban", l: "IBAN" }, { k: "wpsPersonId", l: "WPS person ID (14 digits)" }, { k: "wpsAgentRouting", l: "WPS agent routing" },
  { k: "annualLeaveDays", l: "Annual leave days / year", t: "number" }, { k: "leaveOpeningDays", l: "Leave balance at start", t: "number" },
  { k: "leaveOpeningDate", l: "Leave balance as of", t: "date" },
  { k: "advanceMonthlyRecovery", l: "Advance recovery / month", t: "number" },
  { k: "notes", l: "Notes", t: "textarea" },
];

const SPECS: Record<string, Spec> = {
  customers: {
    title: "Customers", api: "/customers", noun: "customer", refreshLookups: true, scans: "customer", archive: true,
    fields: (lk) => [
      { k: "name", l: "Name", req: true }, { k: "phone", l: "Phone" }, { k: "email", l: "Email", t: "email" },
      { k: "tier", l: "Type", t: "select", o: [["walking", "Walk-in"], ["bulk", "Bulk"], ["credit", "Credit"], ["advance", "Advance"]], req: true },
      { k: "vatTrn", l: "VAT TRN" }, { k: "vatApplicable", l: "Charge VAT", t: "check" },
      { k: "groupId", l: "Group", t: "select", o: opts(lk.customerGroups) }, { k: "creditLimit", l: "Credit limit (empty = none)", t: "number", nullable: true },
      { k: "creditMode", l: "Over the limit", t: "select", o: [["warn", "Warn"], ["block", "Block saving"]], req: true },
      { k: "onHold", l: "On hold (block new work)", t: "check" }, { k: "holdReason", l: "Hold reason" }, { k: "address", l: "Address", t: "textarea" },
    ],
    defaults: () => ({ tier: "walking", vatApplicable: true, creditMode: "warn", creditLimit: null }),
    cols: (lk) => [{ h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Phone", c: s("phone") }, { h: "Type", c: s("tier") }, { h: "Group", c: (r) => nameIn(lk.customerGroups, r.groupId as string) }, { h: "Opening", r: true, c: m("openingBalance") }, { h: "", c: (r) => <a href={`#/customers/${r.id}`} onClick={(e) => e.stopPropagation()}>Statement</a> }],
  },
  agents: {
    title: "Service agents", api: "/agents", noun: "agent", refreshLookups: true, archive: true, canWrite: (can) => can("owner", "manager", "cfo", "accountant"),
    fields: () => [
      { k: "name", l: "Name", req: true }, { k: "phone", l: "Phone" },
      { k: "commissionSettlement", l: "Commission (when paid with agent's card)", t: "select", o: [["deducted", "Deducted straight away"], ["deferred", "Paid to us later"]], req: true },
      { k: "note", l: "Note", t: "textarea" },
    ],
    defaults: (lk) => ({ commissionSettlement: lk.settings.defaultCommissionSettlement }),
    cols: () => [{ h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Phone", c: s("phone") }, { h: "Commission", c: (r) => r.commissionSettlement === "deferred" ? "Paid later" : "Deducted" }, { h: "", c: (r) => <a href={`#/reports/agents/${r.id}`} onClick={(e) => e.stopPropagation()}>Statement</a> }],
  },
  "cash-books": {
    title: "Cash books & cards", api: "/cash-books", noun: "cash book", refreshLookups: true, archive: true, canWrite: (can) => can("owner", "manager", "cfo", "accountant"),
    fields: () => [
      { k: "name", l: "Name", req: true }, { k: "type", l: "Type", t: "select", o: [["debit", "Cash / bank"], ["credit", "Credit card"], ["loan", "Loan"]], req: true },
      { k: "creditLimit", l: "Card limit", t: "number" },
      { k: "statementDay", l: "Card statement day", t: "number", step: "1", nullable: true }, { k: "dueDay", l: "Card due day", t: "number", step: "1", nullable: true }, { k: "alertPercent", l: "Alert when used % above", t: "number", nullable: true },
      { k: "isCustomerCard", l: "This is the customer's own card (govt fee not charged to customer)", t: "check", wide: true },
      { k: "isServiceAgentCard", l: "This is a service agent's card", t: "check", wide: true },
    ],
    defaults: () => ({ type: "debit", creditLimit: 0 }),
    cols: () => [{ h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Type", c: (r) => r.isCustomerCard ? "Customer card" : r.isServiceAgentCard ? "Agent card" : r.type === "debit" ? "Cash / bank" : r.type === "credit" ? "Credit card" : "Loan" }, { h: "Opening", r: true, c: (r) => <Money v={r.type === "credit" ? Number(r.creditLimit) - Number(r.openingBalance) : Number(r.openingBalance)} /> }, { h: "Limit", r: true, c: (r) => r.type === "credit" ? <Money v={Number(r.creditLimit)} /> : "" }],
  },
  staff: {
    title: "Staff", api: "/staff", noun: "staff member", refreshLookups: true, canWrite: (can) => can(...MANAGERS), scans: "staff",
    fields: STAFF_FIELDS, defaults: () => ({ status: "active", payMethod: "cash", annualLeaveDays: 30, joiningDate: todayStr() }),
    cols: (lk) => [{ h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Designation", c: s("designation") }, { h: "Department", c: (r) => nameIn(lk.departments, r.departmentId as string) }, { h: "Joined", c: d("joiningDate") }, { h: "Status", c: (r) => <Badge text={s("status")(r)} tone={r.status === "active" ? "green" : "grey"} /> }],
  },
  owners: {
    title: "Partners", api: "/owners", noun: "partner", refreshLookups: true, archive: true, canWrite: (can) => can("owner"),
    fields: () => [{ k: "name", l: "Name", req: true }, { k: "share", l: "Share (e.g. 50 for 50%)", t: "number" }, { k: "phone", l: "Phone" }],
    defaults: () => ({ share: 0 }),
    cols: () => [{ h: "Name", c: s("name") }, { h: "Share", r: true, c: s("share") }, { h: "Capital at start", r: true, c: m("openingBalance") }],
  },
  departments: {
    title: "Departments", api: "/departments", noun: "department", refreshLookups: true, canWrite: (can) => can(...MANAGERS),
    fields: (lk) => [{ k: "name", l: "Name", req: true }, { k: "headStaffId", l: "Head", t: "select", o: opts(lk.staff) }, { k: "note", l: "Note" }],
    cols: (lk) => [{ h: "Department", c: (r) => <b>{s("name")(r)}</b> }, { h: "Head", c: (r) => nameIn(lk.staff, r.headStaffId as string) }, { h: "Staff", r: true, c: (r) => lk.staff.filter((x) => x.departmentId === r.id && x.status === "active").length }],
  },
  "customer-groups": {
    title: "Customer groups", api: "/customer-groups", noun: "group", refreshLookups: true, canWrite: (can) => can("owner", "manager", "cfo", "accountant"),
    fields: () => [{ k: "name", l: "Group name", req: true }, { k: "note", l: "Note" }],
    cols: (lk) => [{ h: "Group", c: (r) => <b>{s("name")(r)}</b> }, { h: "Customers", r: true, c: (r) => lk.customers.filter((x) => x.groupId === r.id).length }, { h: "Note", c: s("note") }],
  },
  representatives: {
    title: "PRO & referrers", api: "/representatives", noun: "person", refreshLookups: true, archive: true,
    fields: (lk) => [
      { k: "name", l: "Name", req: true }, { k: "phone", l: "Phone" }, { k: "email", l: "Email", t: "email" },
      { k: "isPro", l: "PRO of customers or companies", t: "check" }, { k: "isReferrer", l: "Brings customers (referrer)", t: "check" }, { k: "note", l: "Note" },
      { k: "companyIds", l: "Companies", t: "multi", o: opts(lk.companies) }, { k: "customerIds", l: "Customers", t: "multi", o: opts(lk.customers) },
    ],
    defaults: () => ({ isPro: true, isReferrer: false, companyIds: [], customerIds: [] }),
    cols: (lk) => [{ h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Phone", c: s("phone") }, { h: "Role", c: (r) => [r.isPro && "PRO", r.isReferrer && "Referrer"].filter(Boolean).join(", ") },
      { h: "Acts for", c: (r) => [...(r.companyIds as string[]).map((id) => nameIn(lk.companies, id)), ...(r.customerIds as string[]).map((id) => nameIn(lk.customers, id))].join(", ") }],
  },
  services: {
    title: "Service list", api: "/services", noun: "service", refreshLookups: true, archive: true, canWrite: (can) => can("owner", "manager", "cfo", "accountant"),
    fields: () => [{ k: "name", l: "Service name", req: true }, { k: "category", l: "Category (Amer, Tasheel, Tawjeeh, Insurance…)" }, { k: "note", l: "Note" }, { k: "aliases", l: "Other spellings (one per line)", t: "list" }],
    defaults: () => ({ aliases: [] }),
    cols: () => [{ h: "Service", c: (r) => <b>{s("name")(r)}</b> }, { h: "Category", c: (r) => r.category ? s("category")(r) : <span className="muted">No category</span> }, { h: "Other spellings", c: (r) => (r.aliases as string[]).join(", ") }, { h: "Note", c: s("note") }],
  },
  packages: {
    title: "Packages", api: "/packages", noun: "package", refreshLookups: true, canWrite: (can) => can(...MANAGERS),
    fields: () => [{ k: "name", l: "Package name", req: true }, { k: "note", l: "Note" }],
    defaults: () => ({ steps: [{ description: "", govFee: 0, serviceCharge: 0 }] }),
    cols: () => [{ h: "Package", c: (r) => <b>{s("name")(r)}</b> }, { h: "Steps", c: (r) => ((r.steps as { description: string }[]) ?? []).map((x) => x.description).join(" → ") }, { h: "Total", r: true, c: (r) => <Money v={((r.steps as { govFee: number; serviceCharge: number }[]) ?? []).reduce((a, x) => a + x.govFee + x.serviceCharge, 0)} /> }],
  },
  "referral-groups": {
    title: "Staff / PRO commission groups", api: "/referral-groups", noun: "commission group", canWrite: (can) => can(...MANAGERS),
    fields: (lk) => [
      { k: "name", l: "Group name", req: true }, { k: "representativeId", l: "Person from PRO & referrers", t: "select", o: opts(lk.representatives) }, { k: "to", l: "or another name (staff)" },
      { k: "referrerType", l: "Type", t: "select", o: kv("Staff", "PRO", "Other"), req: true }, { k: "from", l: "Counts from", t: "date" },
      { k: "type", l: "Rule", t: "select", o: [["fixed", "Fixed amount per entry"], ["percent", "% of profit"]], req: true },
      { k: "perEntry", l: "Amount per entry", t: "number" }, { k: "percent", l: "Percent of profit", t: "number" },
      { k: "customerIds", l: "Customers they brought", t: "multi", o: opts(lk.customers) },
    ],
    defaults: () => ({ referrerType: "Staff", type: "fixed", perEntry: 0, percent: 0, customerIds: [] }),
    cols: () => [{ h: "Group", c: (r) => <b>{s("name")(r)}</b> }, { h: "To", c: s("to") }, { h: "Rule", c: (r) => r.type === "percent" ? `${r.percent}% of profit` : `${money(Number(r.perEntry))} per entry` }, { h: "Customers", r: true, c: (r) => ((r.customerIds as string[]) ?? []).length }],
  },
  enquiries: {
    title: "Enquiries", api: "/enquiries", noun: "enquiry",
    fields: (lk) => [
      { k: "date", l: "Date", t: "date", req: true }, { k: "name", l: "Name", req: true }, { k: "phone", l: "Phone" }, { k: "email", l: "Email", t: "email" },
      { k: "service", l: "Service wanted", t: "select", o: kv(...serviceNames(lk)) }, { k: "source", l: "Source", t: "select", o: kv("Walk-in", "Phone", "WhatsApp", "Website", "Referral", "Other") },
      { k: "status", l: "Status", t: "select", o: kv("new", "contacted", "quoted", "won", "lost"), req: true }, { k: "followUp", l: "Follow up on", t: "date" }, { k: "notes", l: "Notes", t: "textarea" },
    ],
    defaults: () => ({ date: todayStr(), status: "new", source: "Walk-in" }),
    cols: () => [{ h: "No", c: s("no") }, { h: "Date", c: d("date") }, { h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Phone", c: s("phone") }, { h: "Service", c: s("service") }, { h: "Follow up", c: d("followUp") }, { h: "Status", c: (r) => <Badge text={s("status")(r)} tone={r.status === "won" ? "green" : r.status === "lost" ? "grey" : "amber"} /> }],
    extra: (r) => r.status !== "won" && <a className="btn2 sm" href={`#/invoices/new?kind=quotation&enquiry=${r.id}`}>Make quotation</a>,
  },
  reminders: {
    title: "My reminders", api: "/reminders", noun: "reminder",
    fields: () => [{ k: "date", l: "Date", t: "date", req: true }, { k: "type", l: "Type", t: "select", o: kv("Follow-up", "Payment", "Renewal", "Call", "Other") }, { k: "title", l: "Reminder", req: true, wide: true }, { k: "amount", l: "Amount", t: "number", nullable: true }, { k: "note", l: "Note", t: "textarea" }, { k: "done", l: "Done", t: "check" }],
    defaults: () => ({ date: todayStr(), type: "Follow-up", done: false }),
    cols: () => [{ h: "Date", c: d("date") }, { h: "Type", c: s("type") }, { h: "Reminder", c: (r) => r.done ? <s>{s("title")(r)}</s> : <b>{s("title")(r)}</b> }, { h: "Amount", r: true, c: (r) => r.amount ? <Money v={Number(r.amount)} /> : "" }],
  },
  "staff-reminders": {
    title: "Staff reminders", api: "/staff-reminders", noun: "staff reminder", canWrite: (can) => can(...MANAGERS),
    fields: (lk) => [{ k: "message", l: "Message", t: "textarea", req: true }, { k: "dueDate", l: "Due date", t: "date" }, { k: "urgent", l: "Urgent", t: "check" }, { k: "staffIds", l: "Staff", t: "multi", o: opts(lk.staff.filter((x) => x.status === "active")) }],
    defaults: () => ({ urgent: false, staffIds: [], doneStaffIds: [], replies: [] }),
    cols: (lk) => [{ h: "Message", c: (r) => <>{r.urgent ? <Badge text="Urgent" tone="red" /> : null} {s("message")(r)}</> }, { h: "Due", c: d("dueDate") }, { h: "Staff", c: (r) => ((r.staffIds as string[]) ?? []).map((id) => nameIn(lk.staff, id) + (((r.doneStaffIds as string[]) ?? []).includes(id) ? " ✓" : "")).join(", ") }, { h: "Status", c: (r) => r.closedAt ? <Badge text="Closed" /> : <Badge text="Open" tone="amber" /> }],
    extra: (r, reload) => <button className="lnk" onClick={(e) => { e.stopPropagation(); act(() => api.post(`/staff-reminders/${r.id}/close`), r.closedAt ? "Reopened." : "Closed.").then(reload); }}>{r.closedAt ? "Reopen" : "Close"}</button>,
  },
  "hub-services": {
    title: "Services hub", api: "/hub-services", noun: "service",
    fields: () => [{ k: "title", l: "Service", req: true }, { k: "category", l: "Category" }, { k: "authority", l: "Authority" }, { k: "officialUrl", l: "Official link" }, { k: "fees", l: "Fees" }, { k: "processingTime", l: "Processing time" }, { k: "requiredDocs", l: "Required documents", t: "textarea" }, { k: "notes", l: "Notes", t: "textarea" }],
    cols: () => [{ h: "Service", c: (r) => <b>{s("title")(r)}</b> }, { h: "Category", c: s("category") }, { h: "Authority", c: s("authority") }, { h: "Fees", c: s("fees") }, { h: "Time", c: s("processingTime") }, { h: "Link", c: (r) => r.officialUrl ? <a href={String(r.officialUrl)} target="_blank" rel="noreferrer" onClick={(e) => e.stopPropagation()}>Open</a> : "" }],
  },
  "hub-contacts": {
    title: "Vendors & contacts", api: "/hub-contacts", noun: "contact",
    fields: () => [{ k: "kind", l: "Kind", t: "select", o: [["vendor", "Vendor"], ["service_provider", "Service provider"], ["specialist", "Specialist"]], req: true }, { k: "name", l: "Name", req: true }, { k: "category", l: "Category" }, { k: "services", l: "Services" }, { k: "contactPerson", l: "Contact person" }, { k: "phone", l: "Phone" }, { k: "whatsapp", l: "WhatsApp" }, { k: "email", l: "Email", t: "email" }, { k: "website", l: "Website" }, { k: "location", l: "Location" }, { k: "commission", l: "Commission" }, { k: "discount", l: "Discount" }, { k: "rating", l: "Rating (1–5)", t: "number", step: "1", nullable: true }, { k: "notes", l: "Notes", t: "textarea" }],
    defaults: () => ({ kind: "vendor" }),
    cols: () => [{ h: "Name", c: (r) => <b>{s("name")(r)}</b> }, { h: "Kind", c: s("kind") }, { h: "Category", c: s("category") }, { h: "Contact", c: s("contactPerson") }, { h: "Phone", c: s("phone") }, { h: "Rating", c: (r) => r.rating ? "★".repeat(Number(r.rating)) : "" }],
  },
};

export function ListPage({ kind }: { kind: string }) {
  const spec = SPECS[kind];
  const lk = useLookups();
  const { can } = useAuth();
  const { query } = useRoute();
  const { data, error, reload } = useApi<Row[]>(spec ? spec.api : null, [kind]);
  const [editing, setEditing] = useState<Row | "new" | null>(query.get("new") && (!spec?.canWrite || spec.canWrite(can)) ? "new" : null);
  const [q, setQ] = useState("");
  const [scanFor, setScanFor] = useState<string | null>(null);
  const [old, setOld] = useState(false);
  if (!spec) return <Page title="Not found"><p>Unknown list.</p></Page>;
  if (!lk) return <Page title={spec.title}><Loading /></Page>;
  const writable = spec.canWrite ? spec.canWrite(can) : true;
  const done = () => { setEditing(null); reload(); if (spec.refreshLookups) invalidateLookups(); };
  const save = async (v: Record<string, unknown>) => {
    const isNew = editing === "new";
    if (kind === "referral-groups" && !v.representativeId && !String(v.to ?? "").trim()) { toastErr(new Error("Choose a person or type a name.")); return; }
    if (await act(() => (isNew ? api.post(spec.api, v) : api.put(`${spec.api}/${(editing as Row).id}`, v)), isNew ? `${spec.noun[0].toUpperCase() + spec.noun.slice(1)} added.` : "Saved.")) done();
  };
  const rows = data?.filter((r) => old || !r.archivedAt).filter((r) => !q || JSON.stringify(r).toLowerCase().includes(q.toLowerCase()));
  const initial = editing === "new" ? { ...(spec.defaults?.(lk) ?? {}) } : editing ? { ...editing } : {};
  return (
    <Page title={spec.title} actions={writable && !editing && <button className="btn" onClick={() => setEditing("new")}>Add {spec.noun}</button>}>
      {error && <ErrorBox error={error} />}
      {editing && (
        <Card title={editing === "new" ? `New ${spec.noun}` : `Edit ${spec.noun}`}>
          {kind === "packages"
            ? <PackageForm initial={initial} onSave={save} onCancel={() => setEditing(null)} />
            : <RecordForm key={editing === "new" ? "new" : editing.id} fields={spec.fields(lk).filter((f) => kind !== "customers" || can(...FINANCE) || !CREDIT.includes(f.k))} initial={initial} onSubmit={save} onCancel={() => setEditing(null)} cols={kind === "staff" ? 4 : 3} />}
        </Card>
      )}
      <Card>
        <div className="row filters"><input placeholder="Search" value={q} onChange={(e) => setQ(e.target.value)} />{spec.archive && <label className="check"><input type="checkbox" checked={old} onChange={(e) => setOld(e.target.checked)} /> Show archived</label>}</div>
        {spec.scans && scanFor && (!(kind === "staff") || writable) && <Scans ownerType={spec.scans} ownerId={scanFor} title={`Scans — ${String(data?.find((r) => r.id === scanFor)?.name ?? "")}`} onClose={() => setScanFor(null)} />}
        <Table rows={rows} rowKey={(r) => r.id} onRow={writable ? (r) => { if (!r.archivedAt) setEditing(r); } : undefined} cols={[
          ...spec.cols(lk),
          ...(old ? [{ h: "Archived", c: (r: Row) => r.archivedAt ? <><Badge text={fmtDate(String(r.archivedAt))} /> {s("archiveReason")(r)}</> : "" }] : []),
          { h: "", c: (r) => (
            <span className="row" onClick={(e) => e.stopPropagation()}>
              {spec.extra?.(r, reload)}
              {spec.scans && (kind !== "staff" || writable) && <button className="lnk" onClick={() => setScanFor(r.id)}>Scans</button>}
              {writable && spec.archive && <ArchiveButton path={spec.api} row={r} done={done} />}
              {writable && !r.archivedAt && <ConfirmButton label="Delete" confirm={`Delete this ${spec.noun}?`} onClick={() => act(() => api.del(`${spec.api}/${r.id}`), "Deleted.").then(() => { reload(); if (spec.refreshLookups) invalidateLookups(); })} />}
            </span>
          ) },
        ]} />
      </Card>
      {["customers", "agents", "cash-books", "owners", "staff"].includes(kind) && <p className="muted small">Opening balances are entered by the owner or CFO on the page <a href="#/opening">Opening balances</a>.</p>}
      {kind === "staff" && <p className="muted small">Leave, payroll and documents: <a href="#/hr" onClick={() => go("/hr")}>HR & payroll</a>.</p>}
    </Page>
  );
}

/** Archive needs a reason; the row stays in old entries and reports and can be restored. */
export function ArchiveButton({ path, row, done }: { path: string; row: { id: string; archivedAt?: unknown }; done: () => void }) {
  const send = (archive: boolean, reason = "") => act(() => api.post(`${path}/${row.id}/archive`, { archive, reason }), archive ? "Archived. Old entries stay." : "Restored.").then((ok) => { if (ok) done(); });
  return row.archivedAt
    ? <button className="lnk" onClick={() => send(false)}>Restore</button>
    : <button className="lnk" onClick={() => { const reason = window.prompt("Why do you archive this? It can't be chosen for new work any more."); if (reason !== null) void send(true, reason); }}>Archive</button>;
}

/** Only finance roles change these on a customer; the server refuses it for others too. */
const CREDIT = ["groupId", "creditLimit", "creditMode", "onHold", "holdReason"];

function PackageForm({ initial, onSave, onCancel }: { initial: Record<string, unknown>; onSave: (v: Record<string, unknown>) => Promise<void>; onCancel: () => void }) {
  const [name, setName] = useState(String(initial.name ?? ""));
  const [note, setNote] = useState(String(initial.note ?? ""));
  const [steps, setSteps] = useState<{ description: string; govFee: number; serviceCharge: number }[]>((initial.steps as never) ?? [{ description: "", govFee: 0, serviceCharge: 0 }]);
  const set = (i: number, p: Partial<(typeof steps)[number]>) => setSteps(steps.map((x, j) => (j === i ? { ...x, ...p } : x)));
  return (
    <form className="form g2" onSubmit={(e) => { e.preventDefault(); void onSave({ ...initial, name, note, steps: steps.filter((x) => x.description.trim()) }); }}>
      <label>Package name<input required value={name} onChange={(e) => setName(e.target.value)} /></label>
      <label>Note<input value={note} onChange={(e) => setNote(e.target.value)} /></label>
      <div className="wide">
        <table className="lines">
          <thead><tr><th>Step / service</th><th className="r">Govt fee</th><th className="r">Service charge</th><th></th></tr></thead>
          <tbody>{steps.map((x, i) => (
            <tr key={i}>
              <td className="w-desc"><input value={x.description} onChange={(e) => set(i, { description: e.target.value })} /></td>
              <td className="w-num"><input type="number" step="0.01" value={x.govFee} onChange={(e) => set(i, { govFee: Number(e.target.value) || 0 })} /></td>
              <td className="w-num"><input type="number" step="0.01" value={x.serviceCharge} onChange={(e) => set(i, { serviceCharge: Number(e.target.value) || 0 })} /></td>
              <td><button type="button" className="lnk red" onClick={() => setSteps(steps.filter((_, j) => j !== i))}>✕</button></td>
            </tr>
          ))}</tbody>
        </table>
        <button type="button" className="btn2 sm" onClick={() => setSteps([...steps, { description: "", govFee: 0, serviceCharge: 0 }])}>+ Add step</button>
      </div>
      <div className="wide row"><button className="btn">Save package</button><button type="button" className="btn2" onClick={onCancel}>Cancel</button></div>
    </form>
  );
}
