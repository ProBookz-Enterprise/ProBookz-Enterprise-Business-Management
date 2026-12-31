/* Shared helpers: hash router, data hook, auth context, formatting, toasts. */
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { ApiError, api, setSessionListener, startSession, type Business, type Role, type Session } from "./api";
import { formatAmount, formatDate, formatDateTime, t } from "./i18n";
import type { Rule } from "./nav";
export { FINANCE, MANAGERS } from "./nav";

// ---------------- formatting ----------------
export const money = (n: number | null | undefined) =>
  formatAmount(Number(n) || 0);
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
  return formatDate(new Date(y, m - 1, day), { day: "2-digit", month: "short", year: "numeric" });
};
export const fmtDT = (d: string | null | undefined) => (d ? formatDateTime(new Date(d)) : "");
export const todayStr = () => {
  const d = new Date(Date.now() + 4 * 3600_000); // UAE time
  return d.toISOString().slice(0, 10);
};
export const monthStart = (d = todayStr()) => d.slice(0, 8) + "01";
export const thisMonth = () => todayStr().slice(0, 7);
export const monthLabel = (m: string) => formatDate(new Date(Number(m.slice(0, 4)), Number(m.slice(5, 7)) - 1, 1), { month: "long", year: "numeric" });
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
  const close = (id: number) => setList((l) => l.filter((x) => x.id !== id));
  return (
    <div className="toasts" role="status" aria-live="polite">
      {list.map((m) => <div key={m.id} className={"toast " + m.kind} onClick={() => close(m.id)}>{m.text}<button aria-label={t("ui.dismiss")} onClick={() => close(m.id)}>✕</button></div>)}
    </div>
  );
}

// ---------------- data hook ----------------
export function useApi<T>(path: string | null, deps: unknown[] = []) {
  const [data, setData] = useState<T | undefined>(undefined);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(!!path);
  const seq = useRef(0);
  const shown = useRef<string | null>(null);
  const load = useCallback(async () => {
    if (!path) return;
    const my = ++seq.current;
    setLoading(true);
    try {
      const d = await api.get<T>(path);
      if (my === seq.current) { shown.current = path; setData(d); setError(null); }
    } catch (e) {
      if (my !== seq.current) return;
      setError(e instanceof Error ? e.message : String(e));
      if (shown.current !== path) setData(undefined); // never show the figures of another filter under an error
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
  /** the server could not be reached when the page opened */
  offline: boolean;
  retry: () => void;
  biz: Business | null;
  role: Role | null;
  has: (module: string) => boolean;
  can: (...roles: Role[]) => boolean;
  /** plan and role both fit */
  allows: (rule: Rule) => boolean;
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

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(null);
  const [ready, setReady] = useState(false);
  const [offline, setOffline] = useState(false);
  const retry = useCallback(() => {
    setOffline(false); setReady(false);
    api.refresh().catch(() => setOffline(true)).finally(() => setReady(true));
  }, []);
  useEffect(() => { setSessionListener(setSession); retry(); }, [retry]);
  const value = useMemo<AuthCtx>(() => {
    const biz = session?.current ?? null;
    // no shortcut for the super admin: inside a business their membership role counts, as in the API
    const has = (m: string) => !!biz && !!session?.modules.includes(m);
    const can = (...roles: Role[]) => !!biz && roles.includes(biz.role);
    return {
      session, ready, offline, retry, biz, role: biz?.role ?? null, has, can,
      allows: (r) => !!biz && (!r.module || has(r.module)) && (!r.roles || can(...r.roles)),
      signIn: startSession,
      signOut: async () => {
        try { await api.post("/auth/logout"); } catch (e) { if (e instanceof ApiError && e.status === 0) { toastErr(e); return; } } // not signed out on the server: say so
        startSession(null, null); go("/");
      },
      switchTo: async (tenantId) => {
        try {
          const r = await api.post<{ accessToken: string; session: Session }>("/auth/switch", { tenantId });
          go("/"); startSession(r.accessToken, r.session);
          toastOk(t("app.switched", { business: r.session.current?.name ?? "" }));
        } catch (e) { toastErr(e); }
      },
    };
  }, [session, ready, offline, retry]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

// ---------------- lookups (dropdown lists), cached per business ----------------
export interface Lookups {
  customers: { id: string; name: string; phone: string; tier: string; vatApplicable: boolean; onHold: boolean; groupId: string | null; archived: boolean }[];
  agents: { id: string; name: string; commissionSettlement: string; archived: boolean }[];
  cashBooks: { id: string; name: string; type: string; isCustomerCard: boolean; isServiceAgentCard: boolean; archived: boolean }[];
  staff: { id: string; name: string; status: string; departmentId: string | null }[];
  owners: { id: string; name: string; archived: boolean }[];
  departments: { id: string; name: string }[];
  packages: { id: string; name: string; note: string; steps: { description: string; govFee: number; serviceCharge: number }[] }[];
  companies: { id: string; name: string; customerId: string | null; archived: boolean }[];
  customerGroups: { id: string; name: string }[];
  representatives: { id: string; name: string; isPro: boolean; isReferrer: boolean; companyIds: string[]; customerIds: string[]; archived: boolean }[];
  services: { id: string; name: string; category: string; aliases: string[]; archived: boolean }[];
  settings: Settings;
}
export interface Settings {
  tenantId: string; version: number; openingDate: string | null; autoRules: boolean; businessName: string; tradeName: string; address: string; trn: string; mobile: string; phone: string; whatsapp: string; email: string;
  bankName: string; bankAccount: string; iban: string; currency: string; vatRate: number; vatInclusive: boolean; vatQuarterEndMonth: number; claimInputVat: boolean;
  invoiceHeader: string; invoiceFooter: string; invoiceTerms: string; quotationTerms: string; statementFooter: string; prefixes: Record<string, string>;
  expiryWarningDays: number; hideUnapproved: boolean; approvals: boolean; twoPeople: boolean; creditWarnPercent: number; defaultServiceCharge: number; defaultAgentCommission: number; defaultAgentFee: number;
  defaultCommissionSettlement: string; serviceTypes: string[]; expenseCategories: string[]; companyDocTypes: string[]; employeeDocTypes: string[];
  trackerDocTypes: string[]; trackerHolderTypes: string[]; hrEmployerMolId: string; hrEmployerBankRouting: string; hrLeaveNoticeDays: number;
  hrMaxOnLeave: number; hrRounding: number; hrOvertimeRate: number; hrWorkHoursPerDay: number;
}
let lookupCache: { key: string; data: Lookups } | null = null;
let lookupFailed = false;
const lookupSubs = new Set<() => void>();
export const invalidateLookups = () => { lookupCache = null; lookupFailed = false; lookupSubs.forEach((f) => f()); };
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
    if (!key || lookupCache?.key === key || lookupFailed) return;
    api.get<Lookups>("/lookups").then((d) => { lookupCache = { key, data: d }; lookupFailed = false; }).catch(() => { lookupFailed = true; }).finally(() => lookupSubs.forEach((f) => f()));
  }, [key, lookupCache, lookupFailed]);
  return lookupCache?.key === key ? lookupCache.data : null;
}
/** True when the lists could not be loaded; the shell then offers "Try again" instead of an endless "Loading…". */
export function useLookupsFailed() { useLookups(); return lookupFailed; }
/** The choices for new work: no archived parties and no staff who left. The value already chosen stays, so an old entry still shows it. */
export const live = <T extends { id: string; archived?: boolean; status?: string }>(list: T[], keep?: string | null) => list.filter((x) => x.id === keep || (!x.archived && x.status !== "left"));
/** Names for the service box: the service list, the names from Settings and the packages. */
export const serviceNames = (lk: Lookups, packages = false) => [...new Set([...lk.services.filter((s) => !s.archived).flatMap((s) => [s.name, ...s.aliases]), ...lk.settings.serviceTypes, ...(packages ? lk.packages.map((p) => p.name) : [])])];
export const nameIn = (list: { id: string; name: string }[] | undefined, id: string | null | undefined) => list?.find((x) => x.id === id)?.name ?? "";
