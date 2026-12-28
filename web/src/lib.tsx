/* Shared helpers: hash router, data hook, auth context, formatting, toasts. */
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api, setSessionListener, setToken, type Business, type Role, type Session } from "./api";

// ---------------- formatting ----------------
export const money = (n: number | null | undefined) =>
  (Number(n) || 0).toLocaleString("en-AE", { minimumFractionDigits: 2, maximumFractionDigits: 2 });
export const r2 = (n: number) => Math.round((n + Number.EPSILON) * 100) / 100;
/** Warning text when a job loses money (discount bigger than commission + service charge), else "". */
export const lossText = (serviceCharge: number, discount: number, commission: number, fee: number) => {
  const p = r2(serviceCharge - discount + commission - fee);
  if (p > -0.005) return "";
  return `loses ${money(-p)} (discount ${money(discount)} is more than what we earn)${!commission && discount > 0 ? " — commission is 0, did you forget it?" : ""}`;
};
export const fmtDate = (d: string | null | undefined) => {
  if (!d) return "";
  const [y, m, day] = d.slice(0, 10).split("-").map(Number);
  return new Date(y, m - 1, day).toLocaleDateString("en-GB", { day: "2-digit", month: "short", year: "numeric" });
};
export const fmtDT = (d: string | null | undefined) => (d ? new Date(d).toLocaleString("en-GB", { dateStyle: "medium", timeStyle: "short" }) : "");
export const todayStr = () => {
  const d = new Date(Date.now() + 4 * 3600_000); // UAE time
  return d.toISOString().slice(0, 10);
};
export const monthStart = (d = todayStr()) => d.slice(0, 8) + "01";
export const thisMonth = () => todayStr().slice(0, 7);
export const monthLabel = (m: string) => new Date(Number(m.slice(0, 4)), Number(m.slice(5, 7)) - 1, 1).toLocaleDateString("en-GB", { month: "long", year: "numeric" });
export const daysUntil = (d: string | null | undefined) => (d ? Math.round((Date.parse(d.slice(0, 10)) - Date.parse(todayStr())) / 86400000) : null);
export const num = (v: FormDataEntryValue | string | null | undefined) => { const n = parseFloat(String(v ?? "").replace(/,/g, "")); return Number.isFinite(n) ? n : 0; };

// ---------------- hash router ----------------
export interface Route { path: string; parts: string[]; query: URLSearchParams }
const parseHash = (): Route => {
  const raw = location.hash.replace(/^#/, "") || "/";
  const [path, q] = raw.split("?");
  return { path, parts: path.split("/").filter(Boolean), query: new URLSearchParams(q ?? "") };
};
export function useRoute(): Route {
  const [r, setR] = useState(parseHash);
  useEffect(() => {
    const on = () => { setR(parseHash()); window.scrollTo(0, 0); };
    window.addEventListener("hashchange", on);
    return () => window.removeEventListener("hashchange", on);
  }, []);
  return r;
}
export const go = (to: string) => { location.hash = to; };
export const setQuery = (patch: Record<string, string | null>) => {
  const r = parseHash();
  for (const [k, v] of Object.entries(patch)) if (v === null || v === "") r.query.delete(k); else r.query.set(k, v);
  const s = r.query.toString();
  location.hash = r.path + (s ? "?" + s : "");
};

// ---------------- toasts ----------------
type Toast = { id: number; text: string; kind: "ok" | "err" };
let pushToast: (t: Omit<Toast, "id">) => void = () => {};
export const toastOk = (text: string) => pushToast({ text, kind: "ok" });
export const toastErr = (e: unknown) => pushToast({ text: e instanceof Error ? e.message : String(e), kind: "err" });
export function Toasts() {
  const [list, setList] = useState<Toast[]>([]);
  useEffect(() => {
    let n = 0;
    pushToast = (t) => {
      const id = ++n;
      setList((l) => [...l, { ...t, id }]);
      setTimeout(() => setList((l) => l.filter((x) => x.id !== id)), t.kind === "err" ? 7000 : 3500);
    };
  }, []);
  return <div className="toasts">{list.map((t) => <div key={t.id} className={"toast " + t.kind} onClick={() => setList((l) => l.filter((x) => x.id !== t.id))}>{t.text}</div>)}</div>;
}

// ---------------- data hook ----------------
export function useApi<T>(path: string | null, deps: unknown[] = []) {
  const [data, setData] = useState<T | undefined>(undefined);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(!!path);
  const seq = useRef(0);
  const load = useCallback(async () => {
    if (!path) return;
    const my = ++seq.current;
    setLoading(true);
    try {
      const d = await api.get<T>(path);
      if (my === seq.current) { setData(d); setError(null); }
    } catch (e) {
      if (my === seq.current) setError(e instanceof Error ? e.message : String(e));
    } finally {
      if (my === seq.current) setLoading(false);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, ...deps]);
  useEffect(() => { load(); }, [load]);
  return { data, error, loading, reload: load, setData };
}

/** Runs an action, shows a toast, and returns true on success. */
export async function act(fn: () => Promise<unknown>, ok?: string) {
  try { await fn(); if (ok) toastOk(ok); return true; } catch (e) { toastErr(e); return false; }
}

// ---------------- auth ----------------
interface AuthCtx {
  session: Session | null;
  ready: boolean;
  biz: Business | null;
  role: Role | null;
  has: (module: string) => boolean;
  can: (...roles: Role[]) => boolean;
  signIn: (accessToken: string, s: Session) => void;
  signOut: () => Promise<void>;
  switchTo: (tenantId: string) => Promise<void>;
}
const Ctx = createContext<AuthCtx>(null as unknown as AuthCtx);
export const useAuth = () => useContext(Ctx);

/** WhatsApp click-to-chat link (no API needed). UAE numbers like 050 123 4567 become 971501234567. */
export function waLink(phone: string | null | undefined, text: string) {
  let d = (phone ?? "").replace(/\D/g, "");
  if (d.startsWith("00")) d = d.slice(2);
  else if (d.startsWith("0")) d = "971" + d.slice(1);
  else if (d.length === 9 && d.startsWith("5")) d = "971" + d;
  return `https://wa.me/${d}?text=${encodeURIComponent(text)}`;
}

export const PLAN_MODULES: Record<string, string[]> = {
  basic: ["core", "sales", "daily", "customers", "money", "reports", "hr", "payroll"],
  full: ["core", "sales", "daily", "customers", "documents", "money", "banking", "reports", "vat", "office", "hr", "payroll", "partners", "hub"],
};
export const MANAGERS: Role[] = ["owner", "manager", "cfo"];
export const FINANCE: Role[] = ["owner", "manager", "cfo", "accountant"];

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(null);
  const [ready, setReady] = useState(false);
  useEffect(() => {
    setSessionListener(setSession);
    api.refresh().finally(() => setReady(true));
  }, []);
  const value = useMemo<AuthCtx>(() => {
    const biz = session?.current ?? null;
    const sa = !!session?.user.isSuperAdmin;
    return {
      session, ready, biz, role: biz?.role ?? null,
      has: (m) => sa || (!!biz && (PLAN_MODULES[biz.plan] ?? []).includes(m)),
      can: (...roles) => sa || (!!biz && roles.includes(biz.role)),
      signIn: (t, s) => { setToken(t); setSession(s); },
      signOut: async () => { await api.post("/auth/logout").catch(() => {}); setToken(null); setSession(null); go("/"); },
      switchTo: async (tenantId) => {
        const r = await api.post<{ accessToken: string; session: Session }>("/auth/switch", { tenantId });
        setToken(r.accessToken); setSession(r.session); go("/");
      },
    };
  }, [session, ready]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

// ---------------- lookups (dropdown lists), cached per business ----------------
export interface Lookups {
  customers: { id: string; name: string; phone: string; tier: string; vatApplicable: boolean; onHold: boolean }[];
  agents: { id: string; name: string; commissionSettlement: string }[];
  cashBooks: { id: string; name: string; type: string; isCustomerCard: boolean; isServiceAgentCard: boolean }[];
  staff: { id: string; name: string; status: string; departmentId: string | null }[];
  owners: { id: string; name: string }[];
  departments: { id: string; name: string }[];
  packages: { id: string; name: string; note: string; steps: { description: string; govFee: number; serviceCharge: number }[] }[];
  companies: { id: string; name: string; customerId: string | null }[];
  settings: Settings;
}
export interface Settings {
  tenantId: string; businessName: string; tradeName: string; address: string; trn: string; mobile: string; phone: string; whatsapp: string; email: string;
  bankName: string; bankAccount: string; iban: string; currency: string; vatRate: number; vatInclusive: boolean; vatQuarterEndMonth: number; claimInputVat: boolean;
  invoiceHeader: string; invoiceFooter: string; invoiceTerms: string; quotationTerms: string; statementFooter: string; prefixes: Record<string, string>;
  expiryWarningDays: number; hideUnapproved: boolean; approvals: boolean; defaultServiceCharge: number; defaultAgentCommission: number; defaultAgentFee: number;
  defaultCommissionSettlement: string; serviceTypes: string[]; expenseCategories: string[]; companyDocTypes: string[]; employeeDocTypes: string[];
  trackerDocTypes: string[]; trackerHolderTypes: string[]; hrEmployerMolId: string; hrEmployerBankRouting: string; hrLeaveNoticeDays: number;
  hrMaxOnLeave: number; hrRounding: number; hrOvertimeRate: number; hrWorkHoursPerDay: number;
}
let lookupCache: { key: string; data: Lookups } | null = null;
const lookupSubs = new Set<() => void>();
export const invalidateLookups = () => { lookupCache = null; lookupSubs.forEach((f) => f()); };
export function useLookups() {
  const { biz } = useAuth();
  const key = biz?.tenantId ?? "";
  const [, tick] = useState(0);
  useEffect(() => {
    const f = () => tick((x) => x + 1);
    lookupSubs.add(f);
    return () => { lookupSubs.delete(f); };
  }, []);
  useEffect(() => {
    if (!key || lookupCache?.key === key) return;
    api.get<Lookups>("/lookups").then((d) => { lookupCache = { key, data: d }; lookupSubs.forEach((f) => f()); }).catch(toastErr);
  }, [key, lookupCache]);
  return lookupCache?.key === key ? lookupCache.data : null;
}
export const nameIn = (list: { id: string; name: string }[] | undefined, id: string | null | undefined) => list?.find((x) => x.id === id)?.name ?? "";
