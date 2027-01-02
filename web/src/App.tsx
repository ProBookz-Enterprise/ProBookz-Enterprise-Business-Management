import { useEffect, useRef, useState, type ReactNode } from "react";
import type { Session } from "./api";
import { t } from "./i18n";
import { AskHost } from "./ask";
import { Toasts, daysUntil, fmtDate, invalidateLookups, useAuth, useLookupsFailed, useRoute, type Route } from "./lib";
import { Icon } from "./icons";
import { FOCUS, MENU, NEW_ITEMS, placeOf, ruleFor, type Group, type NavItem, type Rule } from "./nav";
import { Palette } from "./Palette";
import { AuthFrame, Brand, Page, initials } from "./ui";
import { AcceptInvite, Login, Register, ResetPassword } from "./pages/Auth";
import { Dashboard } from "./pages/Dashboard";
import { BulkEntry } from "./pages/Bulk";
import { DataPool } from "./pages/DataPool";
import { InvoiceForm, InvoiceList, InvoiceView, QuickEntry, WorkItems } from "./pages/Sales";
import { Adjustments, BankImport, Cards, CashBookStatement, CashBooks, Expenses, Loans, Payments, Receipt } from "./pages/Money";
import { AgentStatement, Agents, Commission, CustomerStatement, Customers, Expiry, Partners, ProfitLoss, Receivables, StaffReport, Vat } from "./pages/Reports";
import { Companies, Employees, Office, Tracker } from "./pages/Office";
import { HrPage, PayrollRunPage } from "./pages/Hr";
import { ListPage } from "./pages/Lists";
import { OpeningPage } from "./pages/Opening";
import { RulesPage } from "./pages/Rules";
import { Account, Audit, Backup, SettingsPage, SuperAdmin, Team } from "./pages/Admin";

function screen(r: Route): ReactNode {
  const [a, b, c] = r.parts;
  switch (a) {
    case undefined: return <Dashboard />;
    case "invoices":
      if (b === "new") return <InvoiceForm kind={r.query.get("kind") ?? "invoice"} />;
      if (b && c === "edit") return <InvoiceForm id={b} kind="" />;
      if (b) return <InvoiceView id={b} />;
      return <InvoiceList kind={r.query.get("kind") ?? "invoice"} />;
    case "quick": return <QuickEntry />;
    case "bulk": return <BulkEntry />;
    case "work": return <WorkItems />;
    case "data-pool": return <DataPool />;
    case "customers": return b ? <CustomerStatement id={b} /> : <Customers />;
    case "receivables": return <Receivables />;
    case "payments": return <Payments />;
    case "receipt": return b ? <Receipt id={b} /> : null;
    case "expenses": return <Expenses />;
    case "cash-books": return b ? <CashBookStatement id={b} /> : <CashBooks />;
    case "adjustments": return <Adjustments />;
    case "cards": return <Cards />;
    case "loans": return <Loans />;
    case "bank": return <BankImport />;
    case "reports":
      if (b === "agents") return c ? <AgentStatement id={c} /> : <Agents />;
      if (b === "staff") return <StaffReport />;
      if (b === "pl") return <ProfitLoss />;
      if (b === "commission") return <Commission />;
      return null;
    case "vat": return <Vat />;
    case "expiry": return <Expiry />;
    case "partners": return <Partners />;
    case "companies": return <Companies />;
    case "employees": return <Employees />;
    case "tracker": return <Tracker />;
    case "office": return <Office />;
    case "hr": return <HrPage />;
    case "payroll": return b ? <PayrollRunPage id={b} /> : <HrPage />;
    case "lists": return b ? <ListPage key={b + (r.query.get("new") ?? "")} kind={b} /> : null;
    case "opening": return <OpeningPage />;
    case "rules": return <RulesPage />;
    case "settings": return <SettingsPage />;
    case "team": return <Team />;
    case "audit": return <Audit />;
    case "backup": return <Backup />;
    case "admin": return <SuperAdmin />;
    case "account": return <Account />;
    default: return null;
  }
}

export function App() {
  const auth = useAuth();
  const route = useRoute();
  const [a, b] = route.parts;

  if (!auth.ready) return <div className="auth"><div className="muted" role="status">{t("app.loading")}</div></div>;
  if (auth.offline)
    return <AuthFrame><div className="card"><h1>{t("app.offline")}</h1><p className="muted">{t("app.offlineHelp")}</p><button className="btn" onClick={auth.retry}>{t("app.retry")}</button></div></AuthFrame>;
  if (a === "invite" && b) return <><AcceptInvite token={b} /><Toasts /></>;
  if (a === "reset" && b) return <><ResetPassword token={b} /><Toasts /></>;
  if (!auth.session) return <>{a === "register" ? <Register /> : <Login />}<Toasts /></>;
  if (!auth.biz && (auth.session.businesses.length > 0 || !auth.session.user.isSuperAdmin)) return <><ChooseBusiness /><Toasts /></>;
  // a new key per business: every screen starts again, so no figure of the previous business can stay visible
  return <Shell key={auth.biz?.tenantId ?? "platform"} session={auth.session} route={route} />;
}

function ChooseBusiness() {
  const { session, switchTo, signOut } = useAuth();
  const list = session!.businesses;
  return (
    <AuthFrame><div className="card form g1">
      <h1>{t(list.length ? "app.choose" : "app.noBusiness")}</h1>
      <p className="muted">{t(list.length ? "app.chooseHelp" : "app.noBusinessHelp")}</p>
      {list.map((x) => <button key={x.tenantId} className="btn2" onClick={() => switchTo(x.tenantId)}>{x.name} · {t(`role.${x.role}`)}</button>)}
      <button className="btn" onClick={signOut}>{t("app.signOut")}</button>
    </div></AuthFrame>
  );
}

function NoAccess({ rule }: { rule: Rule }) {
  const { biz, has } = useAuth();
  const plan = rule.module && !has(rule.module);
  return (
    <Page title={t("app.noAccess")} sub="">
      <section className="card locked"><span className="tile amber"><Icon name="alert" /></span><div>
        <p>{plan ? t("app.noAccessPlan", { plan: t(`plan.${biz!.plan}`), business: biz!.name }) : t("app.noAccessRole", { role: t(`role.${biz!.role}`), business: biz!.name })}</p>
        <a href="#/">{t("app.backHome")}</a>
      </div></section>
    </Page>
  );
}

function Shell({ session, route }: { session: Session; route: Route }) {
  const auth = useAuth();
  const { biz, allows } = auth;
  const [open, setOpen] = useState(false);
  const [palette, setPalette] = useState<"search" | "new" | null>(null);
  const listsFailed = useLookupsFailed();
  const main = useRef<HTMLElement>(null);
  const shownPath = useRef(route.path);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k" && biz) { e.preventDefault(); setPalette("search"); }
      if (e.key === "Escape") setOpen(false);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [biz]);
  // after opening another page, the keyboard and screen reader continue at its start
  useEffect(() => { if (shownPath.current !== route.path) { shownPath.current = route.path; main.current?.focus({ preventScroll: true }); window.scrollTo(0, 0); } }, [route.path]);

  const place = placeOf(route.parts, route.query), on = place?.group.id;
  // the group of the person's main work is open at the start; opening a page opens its group
  const [groups, setGroups] = useState<Set<string>>(() => new Set(biz ? FOCUS[biz.role].open : []));
  useEffect(() => { if (on) setGroups((g) => (g.has(on) ? g : new Set(g).add(on))); }, [on]);
  const toggle = (id: string) => setGroups((g) => { const n = new Set(g); if (!n.delete(id)) n.add(id); return n; });
  const rule = ruleFor(route.parts);
  const own = route.parts[0] === "admin" || route.parts[0] === "account";
  const content = own ? (route.parts[0] === "admin" && !session.user.isSuperAdmin ? null : screen(route)) : !biz ? <SuperAdmin /> : rule && !allows(rule) ? <NoAccess rule={rule} /> : screen(route);
  const trialLeft = biz?.status === "trial" && !session.readOnly ? daysUntil(biz.trialEndsOn) : null;
  const trialText = trialLeft !== null && t("app.trial", { n: trialLeft, date: fmtDate(biz!.trialEndsOn) }), lastDays = trialLeft !== null && trialLeft <= 7;
  const newItems = biz && !session.readOnly && NEW_ITEMS.some(allows);

  return (
    <div className="shell">
      <a className="skip" href="#main" onClick={(e) => { e.preventDefault(); main.current?.focus(); }}>{t("app.skip")}</a>
      {open && <div className="shade" onClick={() => setOpen(false)} />}
      <nav id="menu" aria-label={t("app.menu")} className={"side" + (open ? " open" : "")} onClick={(e) => (e.target as HTMLElement).closest("a") && setOpen(false)}>
        <Brand />
        <div className="side-in">
          {biz && <div className="grp">{t("nav.workspace")}</div>}
          {biz && MENU.map((g) => <MenuGroup key={g.id} g={g} items={g.items.filter(allows)} place={place} open={groups.has(g.id)} toggle={toggle} />)}
          {session.user.isSuperAdmin && <><div className="grp">{t("nav.platform")}</div><a href="#/admin" className={"nav1" + (route.parts[0] === "admin" ? " on" : "")} aria-current={route.parts[0] === "admin" ? "page" : undefined}><Icon name="business" />{t("nav.superAdmin")}</a></>}
        </div>
        {biz && <div className={"side-foot" + (session.readOnly || lastDays ? " warn" : "")}><b>{t("app.plan", { plan: t(`plan.${biz.plan}`) })}</b>{trialText && <span>{trialText}</span>}</div>}
      </nav>
      <div className="main">
        <header className="top">
          <button className="btn2 menu-btn" aria-label={t("app.menu")} aria-controls="menu" aria-expanded={open} onClick={() => setOpen(!open)}><Icon name="menu" /></button>
          {biz && <span className="mono" aria-hidden="true">{initials(biz.name)}</span>}
          <div className="company">
            {session.businesses.length > 1
              ? <select aria-label={t("app.business")} value={biz?.tenantId ?? ""} onChange={(e) => auth.switchTo(e.target.value)}>
                  {!biz && <option value="">{t("app.choose")}</option>}
                  {session.businesses.map((b) => <option key={b.tenantId} value={b.tenantId}>{b.name}</option>)}
                </select>
              : <b title={biz?.name}>{biz?.name}</b>}
            {biz && <small className="plan">{t("app.plan", { plan: t(`plan.${biz.plan}`) })}{trialLeft !== null && " · " + t("app.onTrial")}</small>}
            {biz && <small className="role-m">{t(`role.${biz.role}`)}</small>}
          </div>
          {biz && <button className="find" aria-haspopup="dialog" aria-keyshortcuts="Control+K" onClick={() => setPalette("search")}><Icon name="search" /><span>{t("search.button")}</span><kbd>Ctrl K</kbd></button>}
          <span className="push" />
          {newItems && <button className="btn" aria-haspopup="dialog" onClick={() => setPalette("new")}>+ {t("new.button")}</button>}
          <a className="who" href="#/account" title={t("app.account")}><span className="mono round" aria-hidden="true">{initials(session.user.name)}</span><span className="who-text"><b>{session.user.name}</b>{biz && <small>{t(`role.${biz.role}`)}</small>}</span></a>
          <button className="btn2 out" title={t("app.signOut")} aria-label={t("app.signOut")} onClick={auth.signOut}><Icon name="out" /></button>
        </header>
        {trialText && lastDays && <div className="banner">{trialText}</div>}
        {session.readOnly && <div className="banner">{t("app.readOnly", { reason: session.readOnly })}</div>}
        {biz && listsFailed && <div className="banner" role="alert">{t("app.listsFailed")} <button className="lnk" onClick={invalidateLookups}>{t("app.retry")}</button></div>}
        <main id="main" ref={main} tabIndex={-1}>
          {content ?? <Page title={t("app.notFound")}><p><a href="#/">{t("app.backHome")}</a></p></Page>}
        </main>
      </div>
      {palette && <Palette mode={palette} onClose={() => setPalette(null)} />}
      <Toasts />
      <AskHost />
    </div>
  );
}

/** One of the business groups. A group without a page for this person is not drawn. */
function MenuGroup({ g, items, place, open, toggle }: { g: Group; items: NavItem[]; place: ReturnType<typeof placeOf>; open: boolean; toggle: (id: string) => void }) {
  if (!items.length) return null;
  const link = (i: NavItem, className: string) => {
    const here = place?.item === i;
    return <a key={i.to} href={"#" + i.to} className={className + (here ? " on" : "")} aria-current={here ? (place.top ? "page" : "true") : undefined}>{!g.label && <Icon name={g.icon} />}{t(i.label)}</a>;
  };
  if (!g.label) return <>{items.map((i) => link(i, "nav1"))}<div className="grp">{t("nav.modules")}</div></>;
  return (
    <div>
      <button type="button" className={"nav1" + (place?.group === g ? " in" : "")} aria-expanded={open} aria-controls={`menu-${g.id}`} onClick={() => toggle(g.id)}><Icon name={g.icon} /><span>{t(g.label)}</span><Icon name="chevron" className="chev" /></button>
      <div id={`menu-${g.id}`} className="sub" hidden={!open}>{items.map((i) => link(i, "nav2"))}</div>
    </div>
  );
}
