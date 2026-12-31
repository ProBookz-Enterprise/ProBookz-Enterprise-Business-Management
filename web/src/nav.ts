/* The menu, the New list and the page rules in one place. They follow the API's rules (AccessTests, "Role_table"); the API decides, this only avoids dead ends. */
import type { Role } from "./api";
import type { Key } from "./locales/en";

export const APPROVERS: Role[] = ["owner", "cfo"];
export const MANAGERS: Role[] = ["owner", "manager", "cfo"];
export const FINANCE: Role[] = [...MANAGERS, "accountant"];
/** Everyone except PRO. */
export const OFFICE: Role[] = [...FINANCE, "staff"];

export interface Rule { module?: string; roles?: Role[] }
export interface NavItem extends Rule { to: string; label: Key }
type Group = [Key | null, NavItem[]];

const GROUPS: Record<string, Group> = {
  home: [null, [{ to: "/", label: "nav.dashboard" }]],
  daily: ["nav.daily", [
    { to: "/quick", label: "nav.quick", module: "daily", roles: OFFICE },
    { to: "/bulk", label: "nav.bulk", module: "daily", roles: OFFICE },
    { to: "/work", label: "nav.work", module: "daily" },
    { to: "/data-pool", label: "nav.dataPool", module: "daily", roles: OFFICE },
    { to: "/lists/enquiries", label: "nav.enquiries", module: "sales", roles: OFFICE },
  ]],
  sales: ["nav.sales", [
    { to: "/invoices", label: "nav.invoices", module: "sales", roles: OFFICE },
    { to: "/invoices?kind=quotation", label: "nav.quotations", module: "sales", roles: OFFICE },
    { to: "/customers", label: "nav.customers", module: "reports", roles: OFFICE },
    { to: "/receivables", label: "nav.receivables", module: "reports", roles: OFFICE },
  ]],
  money: ["nav.money", [
    { to: "/payments", label: "nav.payments", module: "money", roles: OFFICE },
    { to: "/expenses", label: "nav.expenses", module: "money", roles: OFFICE },
    { to: "/cash-books", label: "nav.cashBooks", module: "money", roles: OFFICE },
    { to: "/adjustments", label: "nav.adjustments", module: "money", roles: FINANCE },
    { to: "/cards", label: "nav.cards", module: "banking", roles: OFFICE },
    { to: "/loans", label: "nav.loans", module: "banking", roles: OFFICE },
    { to: "/bank", label: "nav.bank", module: "banking", roles: FINANCE },
  ]],
  reports: ["nav.reports", [
    { to: "/reports/agents", label: "nav.agents", module: "reports", roles: OFFICE },
    { to: "/reports/staff", label: "nav.staffReport", module: "reports", roles: OFFICE },
    { to: "/reports/pl", label: "nav.pl", module: "reports", roles: FINANCE },
    { to: "/reports/commission", label: "nav.commission", module: "reports", roles: FINANCE },
    { to: "/vat", label: "nav.vat", module: "vat", roles: FINANCE },
    { to: "/expiry", label: "nav.expiry", module: "reports" },
    { to: "/partners", label: "nav.partners", module: "partners", roles: APPROVERS },
  ]],
  documents: ["nav.documents", [
    { to: "/companies", label: "nav.companies", module: "documents" },
    { to: "/employees", label: "nav.employees", module: "documents" },
    { to: "/tracker", label: "nav.tracker", module: "documents" },
  ]],
  office: ["nav.office", [
    { to: "/office", label: "nav.officeAdmin", module: "office", roles: OFFICE },
    { to: "/lists/reminders", label: "nav.reminders" },
    { to: "/lists/staff-reminders", label: "nav.staffReminders", roles: MANAGERS },
    { to: "/lists/hub-services", label: "nav.hub", module: "hub" },
    { to: "/lists/hub-contacts", label: "nav.contacts", module: "hub" },
  ]],
  hr: ["nav.hr", [
    { to: "/hr", label: "nav.hrPayroll", module: "hr" },
    { to: "/lists/departments", label: "nav.departments", module: "hr", roles: MANAGERS },
  ]],
  setup: ["nav.setup", [
    { to: "/lists/agents", label: "nav.agentSetup", roles: OFFICE },
    { to: "/lists/cash-books", label: "nav.cashBookSetup", roles: FINANCE },
    { to: "/lists/representatives", label: "nav.representatives", roles: OFFICE },
    { to: "/lists/customer-groups", label: "nav.customerGroups", roles: FINANCE },
    { to: "/lists/services", label: "nav.services", roles: FINANCE },
    { to: "/rules", label: "nav.rules", roles: FINANCE },
    { to: "/lists/packages", label: "nav.packages", roles: MANAGERS },
    { to: "/opening", label: "nav.opening", roles: APPROVERS },
    { to: "/lists/owners", label: "nav.partnerSetup", module: "partners", roles: ["owner"] },
    { to: "/lists/referral-groups", label: "nav.commissionGroups", module: "reports", roles: MANAGERS },
    { to: "/settings", label: "nav.settings", roles: MANAGERS },
    { to: "/team", label: "nav.team", roles: MANAGERS },
    { to: "/audit", label: "nav.audit", roles: APPROVERS },
    { to: "/backup", label: "nav.backup", roles: APPROVERS },
  ]],
};

/** Same groups for everyone; the first ones follow the person's main job. */
const DEFAULT_ORDER = ["home", "daily", "sales", "money", "reports", "documents", "office", "hr", "setup"];
const ORDER: Partial<Record<Role, string[]>> = {
  accountant: ["home", "money", "reports", "sales", "daily", "documents", "office", "hr", "setup"],
  cfo: ["home", "reports", "money", "daily", "sales", "documents", "office", "hr", "setup"],
};
export const menuFor = (role: Role): Group[] => (ORDER[role] ?? DEFAULT_ORDER).map((k) => GROUPS[k]);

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
  return OTHER[path] ?? Object.values(GROUPS).flatMap((g) => g[1]).find((i) => i.to === path) ?? null;
}
