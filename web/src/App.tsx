import { useState, type ReactNode } from "react";
import type { Role } from "./api";
import { FINANCE, MANAGERS, Toasts, daysUntil, fmtDate, useAuth, useRoute, type Route } from "./lib";
import { AcceptInvite, Login, Register, ResetPassword } from "./pages/Auth";
import { Dashboard } from "./pages/Dashboard";
import { BulkEntry, DataPool, InvoiceForm, InvoiceList, InvoiceView, QuickEntry, WorkItems } from "./pages/Sales";
import { Adjustments, BankImport, Cards, CashBookStatement, CashBooks, Expenses, Loans, Payments, Receipt } from "./pages/Money";
import { AgentStatement, Agents, Commission, CustomerStatement, Customers, Expiry, Partners, ProfitLoss, Receivables, StaffReport, Vat } from "./pages/Reports";
import { Companies, Employees, Office, Tracker } from "./pages/Office";
import { HrPage, PayrollRunPage } from "./pages/Hr";
import { ListPage } from "./pages/Lists";
import { Account, Audit, Backup, SettingsPage, SuperAdmin, Team } from "./pages/Admin";

interface NavItem { to: string; label: string; module?: string; roles?: Role[] }
const NAV: [string, NavItem[]][] = [
  ["", [{ to: "/", label: "Dashboard" }]],
  ["Daily work", [
    { to: "/quick", label: "Quick entry", module: "daily" },
    { to: "/bulk", label: "Bulk entry", module: "daily" },
    { to: "/work", label: "Work items", module: "daily" },
    { to: "/data-pool", label: "Data pool", module: "daily" },
    { to: "/lists/enquiries", label: "Enquiries", module: "sales" },
  ]],
  ["Sales", [
    { to: "/invoices", label: "Invoices", module: "sales" },
    { to: "/invoices?kind=quotation", label: "Quotations", module: "sales" },
    { to: "/customers", label: "Customers", module: "customers" },
    { to: "/receivables", label: "Receivables", module: "reports" },
  ]],
  ["Money", [
    { to: "/payments", label: "Payments", module: "money" },
    { to: "/expenses", label: "Expenses", module: "money" },
    { to: "/cash-books", label: "Cash & bank", module: "money" },
    { to: "/adjustments", label: "Reconcile & adjust", module: "money", roles: FINANCE },
    { to: "/cards", label: "Credit cards", module: "banking" },
    { to: "/loans", label: "Loans", module: "banking" },
    { to: "/bank", label: "Bank statement", module: "banking", roles: FINANCE },
  ]],
  ["Reports", [
    { to: "/reports/agents", label: "Service agents", module: "reports" },
    { to: "/reports/staff", label: "Staff performance", module: "reports" },
    { to: "/reports/pl", label: "Profit & loss", module: "reports", roles: FINANCE },
    { to: "/reports/commission", label: "Staff / PRO commission", module: "reports", roles: FINANCE },
    { to: "/vat", label: "VAT", module: "vat", roles: FINANCE },
    { to: "/expiry", label: "Expiry", module: "reports" },
    { to: "/partners", label: "Partners", module: "partners", roles: ["owner", "cfo"] },
  ]],
  ["Documents", [
    { to: "/companies", label: "Companies", module: "documents" },
    { to: "/employees", label: "Employees", module: "documents" },
    { to: "/tracker", label: "Document tracker", module: "documents" },
  ]],
  ["Office", [
    { to: "/office", label: "Office admin", module: "office" },
    { to: "/lists/reminders", label: "My reminders" },
    { to: "/lists/staff-reminders", label: "Staff reminders", roles: MANAGERS },
    { to: "/lists/hub-services", label: "Services hub", module: "hub" },
    { to: "/lists/hub-contacts", label: "Vendors & contacts", module: "hub" },
  ]],
  ["HR", [
    { to: "/hr", label: "HR & payroll", module: "hr" },
    { to: "/lists/departments", label: "Departments", module: "hr", roles: MANAGERS },
  ]],
  ["Setup", [
    { to: "/lists/agents", label: "Service agents" },
    { to: "/lists/cash-books", label: "Cash books & cards", roles: FINANCE },
    { to: "/lists/packages", label: "Packages", roles: MANAGERS },
    { to: "/lists/owners", label: "Partners", module: "partners", roles: ["owner"] },
    { to: "/lists/referral-groups", label: "Commission groups", roles: MANAGERS },
    { to: "/settings", label: "Settings", roles: MANAGERS },
    { to: "/team", label: "Users & roles", roles: MANAGERS },
    { to: "/audit", label: "Audit log", roles: ["owner", "cfo"] },
    { to: "/backup", label: "Backup", roles: ["owner", "cfo"] },
  ]],
];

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
    case "lists": return b ? <ListPage kind={b} /> : null;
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
  const [open, setOpen] = useState(false);

  if (!auth.ready) return <div className="auth"><div className="muted">Loading ProBookz…</div></div>;
  if (route.parts[0] === "invite" && route.parts[1]) return <><AcceptInvite token={route.parts[1]} /><Toasts /></>;
  if (route.parts[0] === "reset" && route.parts[1]) return <><ResetPassword token={route.parts[1]} /><Toasts /></>;
  if (!auth.session) return <>{route.parts[0] === "register" ? <Register /> : <Login />}<Toasts /></>;
  const { session, biz } = auth;

  if (!biz && !session.user.isSuperAdmin)
    return <div className="auth"><div className="card"><h1>No business yet</h1><p className="muted">Ask the owner of your business to invite you, or sign out and register a new business.</p><button className="btn" onClick={auth.signOut}>Sign out</button></div><Toasts /></div>;

  const visible = (i: NavItem) => (!i.module || auth.has(i.module)) && (!i.roles || auth.can(...i.roles));
  const here = "/" + route.parts.join("/") + (route.parts[0] === "invoices" && route.query.get("kind") === "quotation" ? "?kind=quotation" : "");
  const content = biz || route.parts[0] === "admin" || route.parts[0] === "account" ? screen(route) : <SuperAdmin />;
  const trialLeft = biz?.status === "trial" ? daysUntil(biz.trialEndsOn) : null;

  return (
    <div className="shell">
      <nav className={"side" + (open ? " open" : "")} onClick={() => setOpen(false)}>
        <div className="brand">ProBookz</div>
        {biz && <div className="biz">{biz.name} · {biz.plan === "full" ? "Full" : "Basic"}</div>}
        {biz && NAV.map(([grp, items]) => {
          const shown = items.filter(visible);
          if (!shown.length) return null;
          return (
            <div key={grp}>
              {grp && <div className="grp">{grp}</div>}
              {shown.map((i) => <a key={i.to} href={"#" + i.to} className={here === i.to ? "on" : ""}>{i.label}</a>)}
            </div>
          );
        })}
        {session.user.isSuperAdmin && <><div className="grp">ProBookz</div><a href="#/admin" className={here === "/admin" ? "on" : ""}>Super admin</a></>}
      </nav>
      <div className="main">
        <div className="top">
          <button className="btn2 sm menu-btn" onClick={() => setOpen(!open)}>☰</button>
          <div className="row">
            {session.businesses.length > 1 && (
              <select value={biz?.tenantId ?? ""} onChange={(e) => auth.switchTo(e.target.value)}>
                {session.businesses.map((b) => <option key={b.tenantId} value={b.tenantId}>{b.name}</option>)}
              </select>
            )}
          </div>
          <div className="row">
            <a className="muted small" href="#/account" title="My account">{session.user.name}{biz ? ` · ${biz.role}` : ""}</a>
            <button className="btn2 sm" onClick={auth.signOut}>Sign out</button>
          </div>
        </div>
        {trialLeft !== null && <div className="banner">Free trial: {trialLeft >= 0 ? `${trialLeft} day(s) left (ends ${fmtDate(biz!.trialEndsOn)})` : "ended — you can view and export, but not add data"}. Contact ProBookz to activate your plan.</div>}
        {biz?.status === "suspended" && <div className="banner">This business account is suspended. You can view and export your data. Contact ProBookz.</div>}
        {content ?? <div className="page"><h1>Page not found</h1><p><a href="#/">Back to the dashboard</a></p></div>}
      </div>
      <Toasts />
    </div>
  );
}
