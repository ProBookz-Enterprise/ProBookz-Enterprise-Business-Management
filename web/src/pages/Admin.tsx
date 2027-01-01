import { useState } from "react";
import { api, download, type Role, type Session } from "../api";
import { act, fmtDT, fmtDate, go, invalidateLookups, nameIn, todayStr, toastErr, toastOk, useApi, waLink, useAuth, useLookups, type Settings } from "../lib";
import { t } from "../i18n";
import type { Key } from "../locales/en";
import { APPROVERS } from "../nav";
import { Badge, Card, ConfirmButton, ErrorBox, Loading, Page, RecordForm, Stat, Table, Tabs, kv, type FieldSpec } from "../ui";

// ---------------- settings ----------------
const SETTINGS_GROUPS: [string, string, FieldSpec[]][] = [
  ["business", "Business", [
    { k: "businessName", l: "Business name", req: true }, { k: "tradeName", l: "Trade name" }, { k: "trn", l: "VAT TRN" },
    { k: "mobile", l: "Mobile" }, { k: "phone", l: "Phone" }, { k: "whatsapp", l: "WhatsApp" }, { k: "email", l: "Email", t: "email" },
    { k: "bankName", l: "Bank name" }, { k: "bankAccount", l: "Bank account" }, { k: "iban", l: "IBAN" }, { k: "currency", l: "Currency" },
    { k: "address", l: "Address", t: "textarea" },
  ]],
  ["vat", "VAT & invoices", [
    { k: "vatRate", l: "VAT rate %", t: "number" }, { k: "vatInclusive", l: "Amounts typed include VAT (default)", t: "check" },
    { k: "vatQuarterEndMonth", l: "A VAT quarter ends in month (1–12)", t: "number", step: "1" }, { k: "claimInputVat", l: "Claim input VAT on expenses", t: "check" },
    { k: "invoiceHeader", l: "Invoice header", t: "textarea" }, { k: "invoiceTerms", l: "Invoice terms", t: "textarea" },
    { k: "quotationTerms", l: "Quotation terms", t: "textarea" }, { k: "invoiceFooter", l: "Invoice footer", t: "textarea" }, { k: "statementFooter", l: "Statement footer", t: "textarea" },
  ]],
  ["defaults", "Defaults & approvals", [
    { k: "defaultServiceCharge", l: "Default service charge", t: "number" }, { k: "defaultAgentCommission", l: "Default agent commission", t: "number" },
    { k: "defaultAgentFee", l: "Default agent fee", t: "number" }, { k: "defaultCommissionSettlement", l: "New agents: commission", t: "select", o: [["deducted", "Deducted"], ["deferred", "Paid later"]], req: true },
    { k: "expiryWarningDays", l: "Warn about expiry days before", t: "number", step: "1" },
    { k: "approvals", l: "New entries need approval (manager, then owner/CFO)", t: "check", wide: true },
    { k: "twoPeople", l: t("set.twoPeople"), t: "check", wide: true },
    { k: "creditWarnPercent", l: t("set.creditWarn"), t: "number", step: "1" },
    { k: "hideUnapproved", l: "Reports show approved entries only", t: "check", wide: true },
  ]],
  ["lists", "Lists", [
    { k: "serviceTypes", l: "Services (one per line)", t: "list" }, { k: "expenseCategories", l: "Expense categories (one per line)", t: "list" },
    { k: "companyDocTypes", l: "Company document types", t: "list" }, { k: "employeeDocTypes", l: "Employee document types", t: "list" },
    { k: "trackerDocTypes", l: "Tracked document types", t: "list" }, { k: "trackerHolderTypes", l: "Document holder types", t: "list" },
  ]],
  ["hr", "HR & payroll", [
    { k: "hrEmployerMolId", l: "Employer MOL establishment ID (WPS)" }, { k: "hrEmployerBankRouting", l: "Employer bank routing code (WPS)" },
    { k: "hrLeaveNoticeDays", l: "Annual leave notice days", t: "number", step: "1" }, { k: "hrMaxOnLeave", l: "Max staff on leave at once", t: "number", step: "1" },
    { k: "hrRounding", l: "Round net salary to (0 = no rounding)", t: "number" }, { k: "hrOvertimeRate", l: "Overtime rate (× hourly basic)", t: "number" },
    { k: "hrWorkHoursPerDay", l: "Work hours per day", t: "number" },
  ]],
];

export function SettingsPage() {
  const { data, error, setData } = useApi<Settings>("/settings");
  const history = useApi<History>("/settings/revisions");
  const { can } = useAuth();
  const [tab, setTab] = useState("business");
  const [plan, setPlan] = useState({ from: todayStr(), reason: "" });
  if (error) return <Page title="Settings"><ErrorBox error={error} /></Page>;
  if (!data) return <Page title="Settings"><Loading /></Page>;
  const group = SETTINGS_GROUPS.find((g) => g[0] === tab);
  const saved = (s: Settings) => { setData(s); setPlan({ from: todayStr(), reason: "" }); invalidateLookups(); void history.reload(); };
  // a plain change is saved at once; with a later day, a reason, or a protected field of a manager it becomes a planned change
  const save = async (v: Record<string, unknown>) => {
    const old = data as unknown as Record<string, unknown>;
    const changes = Object.fromEntries(Object.entries(v).filter(([k, x]) => JSON.stringify(x ?? null) !== JSON.stringify(old[k] ?? null)));
    if (!Object.keys(changes).length) { toastOk(t("set.nothing")); return; }
    const ask = !can(...APPROVERS) && Object.keys(changes).some((k) => history.data?.needApproval.includes(k));
    try {
      if (!ask && plan.from <= todayStr() && !plan.reason.trim()) { saved(await api.put<Settings>("/settings", v)); toastOk("Settings saved."); return; }
      const r = await api.post<{ status: string }>("/settings/revisions", { changes, effectiveFrom: plan.from, reason: plan.reason, version: data.version });
      saved(await api.get<Settings>("/settings"));
      toastOk(t(r.status === "applied" ? "set.saved" : r.status === "scheduled" ? "set.planned" : "set.sent", { date: fmtDate(plan.from) }));
    } catch (e) { toastErr(e); }
  };
  return (
    <Page title="Settings">
      <Tabs value={tab} onChange={setTab} tabs={[...SETTINGS_GROUPS.map(([k, l]) => [k, l] as [string, string]), ["numbers", "Number prefixes"], ["history", t("set.history")]]} />
      {tab === "history" ? <SettingsHistory h={history.data} error={history.error} done={async () => saved(await api.get<Settings>("/settings"))} /> : <Card>
        {group
          ? <><RecordForm key={tab + data.version} fields={group[2]} initial={data as unknown as Record<string, unknown>} cols={tab === "lists" ? 2 : 3}
              onSubmit={save} />
            <div className="row" style={{ marginTop: 14 }}>
              <label>{t("set.from")}<input type="date" min={todayStr()} value={plan.from} onChange={(e) => setPlan({ ...plan, from: e.target.value || todayStr() })} /></label>
              <label>{t("set.reason")}<input maxLength={300} value={plan.reason} onChange={(e) => setPlan({ ...plan, reason: e.target.value })} /></label>
              <span className="muted small">{t(can(...APPROVERS) ? "set.planHelp" : "set.askHelp")}</span>
            </div></>
          : <Prefixes s={data} onSaved={saved} />}
      </Card>}
    </Page>
  );
}

interface Revision { id: string; version: number | null; status: string; effectiveFrom: string; changes: Record<string, { from: unknown; to: unknown; askedFrom?: unknown }>; now: Record<string, unknown> | null; reason: string; decisionNote: string; createdAt: string; appliedAt: string | null; proposedBy: string; decidedBy: string }
interface History { version: number; missing: string[]; needApproval: string[]; revisions: Revision[] }
const fieldName = (k: string) => k === "prefixes" ? "Number prefixes" : k === "autoRules" ? t("set.autoRules") : SETTINGS_GROUPS.flatMap((g) => g[2]).find((f) => f.k === k)?.l ?? k;
const fieldValue = (v: unknown): string => v === true ? t("set.yes") : v === false ? t("set.no") : Array.isArray(v) ? v.join(", ") || "—" : v && typeof v === "object" ? Object.entries(v).map(([k, x]) => `${k}: ${x}`).join(", ") : String(v ?? "") || "—";

function SettingsHistory({ h, error, done }: { h: History | undefined; error: string | null; done: () => void }) {
  const { can } = useAuth();
  const decide = (r: Revision, d: string, ok: Key) => act(() => api.post(`/settings/revisions/${r.id}/${d}`, d === "approve" && r.now ? { acceptVersion: h?.version } : {}), t(ok)).then((x) => { if (x) done(); });
  if (error) return <ErrorBox error={error} />;
  if (!h) return <Loading />;
  const tone = { applied: "green", scheduled: "blue", proposed: "amber", rejected: "red", conflict: "red", cancelled: "grey" } as unknown as Record<string, "green">;
  return (
    <>
      {h.missing.length > 0 && <Card title={t("set.missing")}><ul>{h.missing.map((x) => <li key={x}>{x}</li>)}</ul></Card>}
      <Card title={t("set.version", { n: h.version })}>
        <p className="muted small">{t("set.historyHelp")}</p>
        <Table rows={h.revisions} rowKey={(r) => r.id} empty={t("set.noHistory")} cols={[
          { h: t("set.no."), c: (r) => r.version || "" }, { h: t("set.from"), c: (r) => fmtDate(r.effectiveFrom) }, { h: t("set.status"), c: (r) => <Badge text={t(`set.${r.status}` as Key)} tone={tone[r.status]} /> },
          { h: t("set.change"), c: (r) => <>{Object.entries(r.changes).map(([k, c]) => <div key={k} className="small"><b>{fieldName(k)}:</b> {fieldValue(c.from)} → {fieldValue(c.to)}{"askedFrom" in c && <span className="muted"> ({t("set.askedFrom", { value: fieldValue(c.askedFrom) })})</span>}
            {r.now && k in r.now && <div className="neg">{t("set.now", { value: fieldValue(r.now[k]) })}</div>}</div>)}</> },
          { h: t("set.reason"), c: (r) => <>{r.reason}{r.decisionNote && <div className="small muted">{r.decisionNote}</div>}</> }, { h: t("set.by"), c: (r) => <>{r.proposedBy}<div className="small muted">{fmtDT(r.createdAt)}</div></> }, { h: t("set.decidedBy"), c: (r) => r.decidedBy },
          { h: "", c: (r) => can(...APPROVERS) && <span className="row">
            {(r.status === "proposed" || r.status === "conflict") && (r.now
              ? <ConfirmButton label={t("set.approveNow")} confirm={t("set.approveNowAsk")} onClick={() => decide(r, "approve", "set.approvedOk")} />
              : <button className="btn2 sm" onClick={() => decide(r, "approve", "set.approvedOk")}>{t("set.approve")}</button>)}
            {r.status === "proposed" && <><button className="lnk red" onClick={() => decide(r, "reject", "set.rejectedOk")}>{t("set.reject")}</button></>}
            {(r.status === "scheduled" || r.status === "conflict") && <ConfirmButton label={t("set.cancel")} confirm={t("set.cancelAsk")} onClick={() => decide(r, "cancel", "set.cancelledOk")} />}
          </span> },
        ]} />
      </Card>
    </>
  );
}

function Prefixes({ s, onSaved }: { s: Settings; onSaved: (s: Settings) => void }) {
  const [p, setP] = useState({ ...s.prefixes });
  const names: Record<string, string> = { INV: "Invoices", QUO: "Quotations", PAY: "Payments", BILL: "Entries without invoice", ADJ: "Adjustments", ENQ: "Enquiries" };
  return (
    <form className="form g3" onSubmit={async (e) => { e.preventDefault(); await act(async () => onSaved(await api.put<Settings>("/settings", { ...s, prefixes: p })), "Saved."); }}>
      {Object.keys(names).map((k) => <label key={k}>{names[k]}<input maxLength={10} value={p[k] ?? ""} onChange={(e) => setP({ ...p, [k]: e.target.value })} /></label>)}
      <p className="wide muted small">Numbers continue from the last one used (e.g. INV-00042 → INV-00043).</p>
      <div className="wide"><button className="btn">Save</button></div>
    </form>
  );
}

// ---------------- team ----------------
const ROLES: [Role, string][] = [["owner", "Owner — everything"], ["manager", "Manager — daily operations, approvals"], ["cfo", "CFO — finance, final approval"], ["accountant", "Accountant — money & reports"], ["staff", "Staff — entries, invoices, work"], ["pro", "PRO — work items"]];
interface Member { id: string; userId: string; name: string; email: string; role: Role; staffId: string | null; active: boolean; lastLoginAt: string | null }
export function Team() {
  const lk = useLookups();
  const { session, can } = useAuth();
  const [reset, setReset] = useState<{ name: string; link: string } | null>(null);
  const { data, error, reload } = useApi<{ members: Member[]; invitations: { id: string; email: string; role: string; expiresAt: string }[] }>("/team");
  const [inv, setInv] = useState({ email: "", role: "staff", staffId: "" });
  const [link, setLink] = useState<string | null>(null);
  if (!lk) return <Page title="Users & roles"><Loading /></Page>;
  return (
    <Page title="Users & roles">
      <Card title="Invite someone">
        <form className="form g4" onSubmit={async (e) => { e.preventDefault(); try { const r = await api.post<{ link: string }>("/team/invitations", { ...inv, staffId: inv.staffId || null }); setLink(r.link); setInv({ email: "", role: "staff", staffId: "" }); reload(); } catch (err) { toastErr(err); } }}>
          <label>Email<input type="email" required value={inv.email} onChange={(e) => setInv({ ...inv, email: e.target.value })} /></label>
          <label>Role<select value={inv.role} onChange={(e) => setInv({ ...inv, role: e.target.value })}>{ROLES.map(([k, l]) => <option key={k} value={k}>{l}</option>)}</select></label>
          <label>Linked staff file (optional)<select value={inv.staffId} onChange={(e) => setInv({ ...inv, staffId: e.target.value })}><option value="">—</option>{lk.staff.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>
          <div><button className="btn">Create invite link</button></div>
        </form>
        {link && <ShareLink text="Send this link to the person (valid 7 days):" link={link} message={`You are invited to join our business on ProBookz. Open this link to set up your login: ${link}`} />}
      </Card>
      <Card title="Team">
        {error && <ErrorBox error={error} />}
        {reset && <ShareLink text={`Password reset link for ${reset.name} (valid 24 hours, works once):`} link={reset.link} message={`Your ProBookz password reset link (valid 24 hours): ${reset.link}`} />}
        <Table rows={data?.members} rowKey={(m) => m.id} cols={[
          { h: "Name", c: (m) => <><b>{m.name}</b><div className="small muted">{m.email}</div></> },
          { h: "Role", c: (m) => m.userId === session?.user.id ? m.role : <select aria-label={`${t("ui.role")}: ${m.name}`} value={m.role} onChange={(e) => act(() => api.put(`/team/members/${m.id}`, { role: e.target.value, staffId: m.staffId, active: m.active }), "Role changed.").then(reload)}>{ROLES.map(([k]) => <option key={k} value={k}>{k}</option>)}</select> },
          { h: "Staff file", c: (m) => nameIn(lk.staff, m.staffId) },
          { h: "Last sign-in", c: (m) => fmtDT(m.lastLoginAt) },
          { h: "Password", c: (m) => m.userId !== session?.user.id && can("owner") && <button className="lnk" onClick={async () => { try { const r = await api.post<{ link: string }>(`/team/members/${m.id}/reset-link`); setReset({ name: m.name, link: r.link }); } catch (e) { toastErr(e); } }}>Reset link</button> },
          { h: "Access", c: (m) => m.userId === session?.user.id ? <Badge text="You" tone="blue" /> : <button className={m.active ? "lnk red" : "lnk"} onClick={() => act(() => api.put(`/team/members/${m.id}`, { role: m.role, staffId: m.staffId, active: !m.active }), m.active ? "Access removed." : "Access restored.").then(reload)}>{m.active ? "Remove access" : "Restore access"}</button> },
        ]} />
      </Card>
      {(data?.invitations.length ?? 0) > 0 && <Card title="Open invitations">
        <Table rows={data!.invitations} cols={[{ h: "Email", c: (i) => i.email }, { h: "Role", c: (i) => i.role }, { h: "Expires", c: (i) => fmtDate(i.expiresAt) }, { h: "", c: (i) => <ConfirmButton label="Withdraw" confirm="Withdraw this invitation?" onClick={() => act(() => api.del(`/team/invitations/${i.id}`), "Withdrawn.").then(reload)} /> }]} />
      </Card>}
    </Page>
  );
}

// ---------------- audit ----------------
export function Audit() {
  const { data, error } = useApi<{ id: string; createdAt: string; action: string; entityType: string; entityId: string; changes: string; user: string | null }[]>("/team/audit?take=300");
  const [open, setOpen] = useState<string | null>(null);
  return (
    <Page title="Audit log">
      {error && <ErrorBox error={error} />}
      <Card>
        <p className="muted small">Every change to money, parties, service rules, opening balances and settings — who did it and what changed.</p>
        <Table rows={data} rowKey={(a) => a.id} onRow={(a) => setOpen(open === a.id ? null : a.id)} cols={[
          { h: "When", c: (a) => fmtDT(a.createdAt) }, { h: "Who", c: (a) => a.user ?? "system" },
          { h: "Action", c: (a) => <Badge text={a.action} tone={a.action === "deleted" ? "red" : a.action === "added" ? "green" : "blue"} /> },
          { h: "What", c: (a) => a.entityType },
          { h: "Changes", c: (a) => open === a.id ? <pre className="small" style={{ whiteSpace: "pre-wrap", maxWidth: 600 }}>{JSON.stringify(JSON.parse(a.changes), null, 1)}</pre> : <span className="muted small">click to see</span> },
        ]} />
      </Card>
    </Page>
  );
}

// ---------------- backup ----------------
export function Backup() {
  const { can } = useAuth();
  const [busy, setBusy] = useState(false);
  const importFile = async (f: File) => {
    if (!confirm(`Import ${f.name} into this business? This only works for a new, empty business.`)) return;
    setBusy(true);
    try {
      const r = await api.post<{ imported: Record<string, number> }>("/data/import", await f.text());
      invalidateLookups();
      alert("Imported:\n" + Object.entries(r.imported).map(([k, n]) => `${k}: ${n}`).join("\n"));
    } catch (e) { toastErr(e); } finally { setBusy(false); }
  };
  return (
    <Page title="Backup">
      <Card title="Download a backup">
        <p>Downloads all of this business's data as one file. Keep it safe — it can be imported into a new business, or into the ProBookz offline app.</p>
        <button className="btn" onClick={() => download("/data/export").catch(toastErr)}>Download backup ({todayStr()})</button>
      </Card>
      {can("owner") && <Card title="Import">
        <p>Bring in data from the <b>ProBookz offline app</b> (its backup file) or from another ProBookz backup. Only for a new business with no entries yet.</p>
        <input type="file" aria-label={t("ui.file")} accept=".json,application/json" disabled={busy} onChange={(e) => { const f = e.target.files?.[0]; if (f) importFile(f); e.target.value = ""; }} />
        {busy && <p className="muted">Importing…</p>}
      </Card>}
    </Page>
  );
}

// ---------------- super admin (ProBookz staff) ----------------
interface TenantRow { id: string; name: string; plan: string; status: string; trialEndsOn: string | null; paidUntil: string | null; country: string; adminNote: string; createdAt: string; owner: string | null; users: number; records: number; lastActivity: string | null }
export function SuperAdmin() {
  const { session } = useAuth();
  const stats = useApi<Record<string, number>>(session?.user.isSuperAdmin ? "/admin/stats" : null);
  const list = useApi<TenantRow[]>(session?.user.isSuperAdmin ? "/admin/tenants" : null);
  const [edit, setEdit] = useState<TenantRow | null>(null);
  const [q, setQ] = useState("");
  const [resetEmail, setResetEmail] = useState("");
  const [reset, setReset] = useState<string | null>(null);
  if (!session?.user.isSuperAdmin) return <Page title="Super admin"><p>Not allowed.</p></Page>;
  const rows = list.data?.filter((t) => (t.name + " " + (t.owner ?? "")).toLowerCase().includes(q.toLowerCase()));
  const today = todayStr();
  return (
    <Page title="ProBookz — all businesses">
      {stats.data && <div className="grid">
        <Stat label="Businesses" value={stats.data.businesses} /><Stat label="Active (paid)" value={stats.data.active} tone="green" />
        <Stat label="On trial" value={stats.data.trial} /><Stat label="Expired" value={stats.data.expired} tone="red" />
        <Stat label="Suspended" value={stats.data.suspended} /><Stat label="Basic / Full" value={`${stats.data.basic} / ${stats.data.full}`} />
      </div>}
      {edit && <Card title={`Billing — ${edit.name}`}>
        <RecordForm key={edit.id} cols={4} initial={edit as unknown as Record<string, unknown>}
          fields={[{ k: "plan", l: "Plan", t: "select", o: [["basic", "Basic"], ["full", "Full"]], req: true }, { k: "status", l: "Status", t: "select", o: kv("trial", "active", "suspended"), req: true }, { k: "trialEndsOn", l: "Trial ends", t: "date" }, { k: "paidUntil", l: "Paid until", t: "date" }, { k: "adminNote", l: "Note (payments received, contact…)", t: "textarea" }]}
          onCancel={() => setEdit(null)} onSubmit={async (v) => { if (await act(() => api.put(`/admin/tenants/${edit.id}`, v), "Updated.")) { setEdit(null); list.reload(); stats.reload(); } }} />
      </Card>}
      <Card title="Password reset for any user">
        <form className="row" onSubmit={async (e) => { e.preventDefault(); try { const r = await api.post<{ link: string }>("/admin/users/reset-link", { email: resetEmail }); setReset(r.link); } catch (err) { toastErr(err); } }}>
          <input type="email" required placeholder="User's email" value={resetEmail} onChange={(e) => setResetEmail(e.target.value)} />
          <button className="btn sm">Make reset link</button>
        </form>
        {reset && <ShareLink text="Send this to the user (valid 24 hours, works once):" link={reset} message={`Your ProBookz password reset link (valid 24 hours): ${reset}`} />}
      </Card>
      <Card>
        <div className="row filters"><input placeholder="Search business or owner email" value={q} onChange={(e) => setQ(e.target.value)} /></div>
        {list.error && <ErrorBox error={list.error} />}
        <Table rows={rows} rowKey={(t) => t.id} onRow={(t) => setEdit(t)} cols={[
          { h: "Business", c: (t) => <><b>{t.name}</b><div className="small muted">{t.owner}</div></> },
          { h: "Plan", c: (t) => <Badge text={t.plan} tone={t.plan === "full" ? "blue" : "grey"} /> },
          { h: "Status", c: (t) => { const exp = (t.status === "trial" && t.trialEndsOn && t.trialEndsOn < today) || (t.status === "active" && t.paidUntil && t.paidUntil < today); return <Badge text={exp ? `${t.status} — expired` : t.status} tone={t.status === "suspended" || exp ? "red" : t.status === "active" ? "green" : "amber"} />; } },
          { h: "Trial ends", c: (t) => fmtDate(t.trialEndsOn) }, { h: "Paid until", c: (t) => fmtDate(t.paidUntil) },
          { h: "Users", r: true, c: (t) => t.users }, { h: "Entries", r: true, c: (t) => t.records }, { h: "Last activity", c: (t) => fmtDT(t.lastActivity) },
          { h: "Joined", c: (t) => fmtDate(t.createdAt) },
        ]} />
      </Card>
    </Page>
  );
}

/** Shows a one-time link with Copy and WhatsApp buttons (no email service yet). */
function ShareLink({ text, link, message }: { text: string; link: string; message: string }) {
  return (
    <div className="note" style={{ marginTop: 10, marginBottom: 10 }}>
      {text}<br /><code style={{ wordBreak: "break-all" }}>{link}</code>
      <div className="row" style={{ marginTop: 6 }}>
        <button className="btn2 sm" onClick={() => navigator.clipboard.writeText(link).then(() => toastOk("Copied."))}>Copy</button>
        <a className="btn2 sm" href={waLink("", message)} target="_blank" rel="noreferrer">Send by WhatsApp</a>
      </div>
    </div>
  );
}

// ---------------- my account ----------------
export function Account() {
  const { session, signIn } = useAuth();
  const [v, setV] = useState({ currentPassword: "", newPassword: "", again: "" });
  const [busy, setBusy] = useState(false);
  if (!session) return null;
  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (v.newPassword !== v.again) { toastErr(new Error("The two new passwords are not the same.")); return; }
    setBusy(true);
    try {
      const r = await api.post<{ accessToken: string; session: Session }>("/auth/change-password", { currentPassword: v.currentPassword, newPassword: v.newPassword });
      signIn(r.accessToken, r.session);
      setV({ currentPassword: "", newPassword: "", again: "" });
      toastOk("Password changed. Other devices have been signed out.");
    } catch (err) { toastErr(err); } finally { setBusy(false); }
  };
  return (
    <Page title="My account">
      <Card title="Details">
        <p><b>{session.user.name}</b><br /><span className="muted">{session.user.email}</span></p>
        <Table rows={session.businesses} rowKey={(b) => b.tenantId} cols={[{ h: "Business", c: (b) => b.name }, { h: "Role", c: (b) => b.role }, { h: "Plan", c: (b) => b.plan }, { h: "Status", c: (b) => b.status }]} />
      </Card>
      <Card title="Change password">
        <form className="form g3" onSubmit={submit}>
          <label>Current password<input type="password" required autoComplete="current-password" value={v.currentPassword} onChange={(e) => setV({ ...v, currentPassword: e.target.value })} /></label>
          <label>New password (8+ characters)<input type="password" required minLength={8} autoComplete="new-password" value={v.newPassword} onChange={(e) => setV({ ...v, newPassword: e.target.value })} /></label>
          <label>New password again<input type="password" required minLength={8} autoComplete="new-password" value={v.again} onChange={(e) => setV({ ...v, again: e.target.value })} /></label>
          <div className="wide"><button className="btn" disabled={busy}>{busy ? "Saving…" : "Change password"}</button> <button type="button" className="btn2" onClick={() => go("/")}>Back</button></div>
        </form>
      </Card>
    </Page>
  );
}
