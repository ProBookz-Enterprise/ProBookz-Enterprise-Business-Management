/* The menu, the New list and the page rules in one place. They follow the API's rules (AccessTests, "Role_table"); the API decides, this only avoids dead ends. */
import type { Role } from "./api";
import type { IconName } from "./icons";
import type { Key } from "./locales/en";

export const APPROVERS: Role[] = ["owner", "cfo"];
export const MANAGERS: Role[] = ["owner", "manager", "cfo"];
export const FINANCE: Role[] = [...MANAGERS, "accountant"];
/** Everyone except PRO. */
export const OFFICE: Role[] = [...FINANCE, "staff"];

export interface Rule { module?: string; roles?: Role[] }
export interface NavItem extends Rule { to: string; label: Key; /** one line under the page title */ about?: Key }
export interface Group { id: string; label: Key | null; icon: IconName; items: NavItem[] }

/** The eight business groups of the approved reference. Every page has one home; a page that is not built yet is not listed. */
export const MENU: Group[] = [
  { id: "home", label: null, icon: "home", items: [{ to: "/", label: "nav.dashboard" }] },
  { id: "sales", label: "nav.g.sales", icon: "sales", items: [
    { to: "/customers", label: "nav.customers", about: "about.customers", module: "reports", roles: OFFICE },
    { to: "/invoices", label: "nav.invoices", about: "about.invoices", module: "sales", roles: OFFICE },
    { to: "/invoices?kind=quotation", label: "nav.quotations", about: "about.quotations", module: "sales", roles: OFFICE },
    { to: "/lists/customer-groups", label: "nav.customerGroups", about: "about.customerGroups", roles: FINANCE },
    { to: "/lists/representatives", label: "nav.representatives", about: "about.representatives", roles: OFFICE },
  ] },
  { id: "service", label: "nav.g.service", icon: "service", items: [
    { to: "/quick", label: "nav.quick", about: "about.quick", module: "daily", roles: OFFICE },
    { to: "/bulk", label: "nav.bulk", about: "about.bulk", module: "daily", roles: OFFICE },
    { to: "/work", label: "nav.work", about: "about.work", module: "daily" },
    { to: "/data-pool", label: "nav.dataPool", about: "about.dataPool", module: "daily", roles: OFFICE },
    { to: "/lists/packages", label: "nav.packages", about: "about.packages", roles: MANAGERS },
    { to: "/lists/services", label: "nav.services", about: "about.services", roles: FINANCE },
    { to: "/rules", label: "nav.rules", about: "about.rules", roles: FINANCE },
  ] },
  { id: "finance", label: "nav.g.finance", icon: "finance", items: [
    { to: "/payments", label: "nav.payments", about: "about.payments", module: "money", roles: OFFICE },
    { to: "/receivables", label: "nav.receivables", about: "about.receivables", module: "reports", roles: OFFICE },
    { to: "/expenses", label: "nav.expenses", about: "about.expenses", module: "money", roles: OFFICE },
    { to: "/cash-books", label: "nav.cashBooks", about: "about.cashBooks", module: "money", roles: OFFICE },
    { to: "/adjustments", label: "nav.adjustments", about: "about.adjustments", module: "money", roles: FINANCE },
    { to: "/cards", label: "nav.cards", about: "about.cards", module: "banking", roles: OFFICE },
    { to: "/loans", label: "nav.loans", about: "about.loans", module: "banking", roles: OFFICE },
    { to: "/bank", label: "nav.bank", about: "about.bank", module: "banking", roles: FINANCE },
    { to: "/lists/cash-books", label: "nav.cashBookSetup", about: "about.cashBookSetup", roles: FINANCE },
  ] },
  { id: "accounting", label: "nav.g.accounting", icon: "accounting", items: [
    { to: "/reports/pl", label: "nav.pl", about: "about.pl", module: "reports", roles: FINANCE },
    { to: "/vat", label: "nav.vat", about: "about.vat", module: "vat", roles: FINANCE },
    { to: "/reports/agents", label: "nav.agents", about: "about.agents", module: "reports", roles: OFFICE },
    { to: "/reports/staff", label: "nav.staffReport", about: "about.staffReport", module: "reports", roles: OFFICE },
    { to: "/reports/commission", label: "nav.commission", about: "about.commission", module: "reports", roles: FINANCE },
    { to: "/opening", label: "nav.opening", about: "about.opening", roles: APPROVERS },
  ] },
  { id: "documents", label: "nav.g.documents", icon: "documents", items: [
    { to: "/companies", label: "nav.companies", about: "about.companies", module: "documents" },
    { to: "/employees", label: "nav.employees", about: "about.employees", module: "documents" },
    { to: "/tracker", label: "nav.tracker", about: "about.tracker", module: "documents" },
    { to: "/expiry", label: "nav.expiry", about: "about.expiry", module: "reports" },
  ] },
  { id: "hr", label: "nav.g.hr", icon: "hr", items: [
    { to: "/hr", label: "nav.hrPayroll", about: "about.hrPayroll", module: "hr" },
    { to: "/lists/departments", label: "nav.departments", about: "about.departments", module: "hr", roles: MANAGERS },
    { to: "/office", label: "nav.officeAdmin", about: "about.officeAdmin", module: "office", roles: OFFICE },
    { to: "/lists/reminders", label: "nav.reminders", about: "about.reminders" },
    { to: "/lists/staff-reminders", label: "nav.staffReminders", about: "about.staffReminders", roles: MANAGERS },
  ] },
  { id: "customer", label: "nav.g.customer", icon: "customer", items: [
    { to: "/lists/enquiries", label: "nav.enquiries", about: "about.enquiries", module: "sales", roles: OFFICE },
    { to: "/lists/hub-services", label: "nav.hub", about: "about.hub", module: "hub" },
    { to: "/lists/hub-contacts", label: "nav.contacts", about: "about.contacts", module: "hub" },
  ] },
  { id: "business", label: "nav.g.business", icon: "business", items: [
    { to: "/partners", label: "nav.partners", about: "about.partners", module: "partners", roles: APPROVERS },
    { to: "/lists/owners", label: "nav.partnerSetup", about: "about.partnerSetup", module: "partners", roles: ["owner"] },
    { to: "/lists/agents", label: "nav.agentSetup", about: "about.agentSetup", roles: OFFICE },
    { to: "/lists/referral-groups", label: "nav.commissionGroups", about: "about.commissionGroups", module: "reports", roles: MANAGERS },
    { to: "/settings", label: "nav.settings", about: "about.settings", roles: MANAGERS },
    { to: "/team", label: "nav.team", about: "about.team", roles: MANAGERS },
    { to: "/audit", label: "nav.audit", about: "about.audit", roles: APPROVERS },
    { to: "/backup", label: "nav.backup", about: "about.backup", roles: APPROVERS },
  ] },
];

/** What a role does most: the group that is open at the start and the tasks on the dashboard. It orders pages and gives no right to any of them. */
export const FOCUS: Record<Role, { open: string[]; tasks: string[] }> = {
  owner: { open: ["sales"], tasks: ["/data-pool", "/invoices", "/receivables", "/payments", "/reports/pl", "/team"] },
  manager: { open: ["service"], tasks: ["/quick", "/bulk", "/work", "/data-pool", "/invoices", "/customers"] },
  cfo: { open: ["finance"], tasks: ["/data-pool", "/receivables", "/reports/pl", "/vat", "/cash-books", "/bank"] },
  accountant: { open: ["finance"], tasks: ["/payments", "/expenses", "/receivables", "/bank", "/vat", "/data-pool"] },
  staff: { open: ["service"], tasks: ["/quick", "/bulk", "/work", "/invoices", "/customers", "/payments"] },
  pro: { open: ["service"], tasks: ["/work", "/companies", "/employees", "/tracker", "/expiry", "/lists/reminders"] },
};

export const NEW_ITEMS: NavItem[] = [
  { to: "/quick", label: "new.quick", module: "daily", roles: OFFICE },
  { to: "/bulk", label: "new.bulk", module: "daily", roles: OFFICE },
  { to: "/invoices/new", label: "new.invoice", module: "sales", roles: OFFICE },
  { to: "/invoices/new?kind=quotation", label: "new.quotation", module: "sales", roles: OFFICE },
  { to: "/lists/customers?new=1", label: "new.customer", roles: OFFICE },
  { to: "/payments", label: "new.payment", module: "money", roles: OFFICE },
  { to: "/expenses", label: "new.expense", module: "money", roles: OFFICE },
  { to: "/lists/enquiries?new=1", label: "new.enquiry", module: "sales", roles: OFFICE },
  { to: "/lists/reminders?new=1", label: "new.reminder" },
];

/** Pages that are not in the menu. */
const OTHER: Record<string, Rule> = {
  "/receipt": { module: "money", roles: OFFICE },
  "/payroll": { module: "payroll", roles: FINANCE },
  "/lists/customers": { roles: OFFICE },
  "/lists/staff": { roles: MANAGERS },
};

/** The rule for a page address, or null when everybody may open it. */
export function ruleFor(parts: string[]): Rule | null {
  const path = "/" + parts.slice(0, parts[0] === "lists" || parts[0] === "reports" ? 2 : 1).join("/");
  return OTHER[path] ?? itemAt(path) ?? null;
}
export const itemAt = (to: string) => MENU.flatMap((g) => g.items).find((i) => i.to === to);

/** Pages that belong to a page of the menu. */
const UNDER: Record<string, string> = { "/receipt": "/payments", "/payroll": "/hr", "/lists/customers": "/customers", "/lists/staff": "/hr" };
/** Where a page lives in the menu; `top` when it is the menu page itself and not a detail of it. */
export function placeOf(parts: string[], query: URLSearchParams): { group: Group; item: NavItem; top: boolean } | null {
  const path = "/" + parts.slice(0, parts[0] === "lists" || parts[0] === "reports" ? 2 : 1).join("/");
  const to = UNDER[path] ?? (path === "/invoices" && query.get("kind") === "quotation" ? "/invoices?kind=quotation" : path);
  for (const group of MENU) for (const item of group.items) if (item.to === to) return { group, item, top: !UNDER[path] && "/" + parts.join("/") === path && !query.get("id") };
  return null;
}
