/*
 * Small fetch client: adds the access token, refreshes it once on 401 (refresh token is an httpOnly cookie).
 * Each browser tab keeps its own business: a refresh names it, and a request made for one business is never repeated in another.
 */
import { t } from "./i18n";

const BASE = (import.meta.env.VITE_API_URL ?? "").replace(/\/$/, "") + "/api/v1";

let accessToken: string | null = null;
let tenantId: string | null = null;
let refreshing: Promise<boolean> | null = null;
let onSession: ((s: Session | null) => void) | null = null;

export type Role = "owner" | "manager" | "cfo" | "accountant" | "staff" | "pro";
export interface Business {
  tenantId: string; name: string; role: Role; plan: "basic" | "full"; status: string;
  trialEndsOn: string | null; paidUntil: string | null; staffId: string | null;
}
export interface Session {
  user: { id: string; email: string; name: string; isSuperAdmin: boolean };
  current: Business | null;
  /** what the plan includes, from the API */
  modules: string[];
  /** why nothing can be added or changed right now (trial ended, suspended, expired), else null */
  readOnly: string | null;
  businesses: Business[];
}

export class ApiError extends Error {
  constructor(message: string, public status: number, public code?: string, public value?: number) { super(message); }
}

export function setSessionListener(fn: (s: Session | null) => void) { onSession = fn; }
export function startSession(token: string | null, s: Session | null) {
  accessToken = token;
  tenantId = s?.current?.tenantId ?? null;
  onSession?.(s);
}

/** Like fetch, but a lost connection gives a message people understand. status 0 = the server was not reached. */
const send = (path: string, init: RequestInit) => fetch(BASE + path, { credentials: "include", ...init }).catch(() => { throw new ApiError(t("err.network"), 0); });
/** Two tabs share one refresh cookie that changes every time, so they take turns. */
const oneTabAtATime = <T,>(fn: () => Promise<T>): Promise<T> => (navigator.locks ? navigator.locks.request("pb-refresh", fn) as Promise<T> : fn());

async function refresh(): Promise<boolean> {
  refreshing ??= (async () => {
    try {
      return await oneTabAtATime(async () => {
        const r = await send("/auth/refresh", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ tenantId }) });
        if (r.status === 401) { startSession(null, null); return false; }
        if (!r.ok) throw new ApiError(t("err.status", { status: r.status }), r.status);
        const j = await r.json();
        startSession(j.accessToken, j.session);
        return true;
      });
    } finally { setTimeout(() => (refreshing = null), 0); }
  })();
  return refreshing;
}

export async function request<T = unknown>(method: string, path: string, body?: unknown, retry = true, key?: string): Promise<T> {
  const startedIn = tenantId;
  const headers: Record<string, string> = {};
  if (accessToken) headers.Authorization = "Bearer " + accessToken;
  if (key) headers["Idempotency-Key"] = key;
  const isJson = body !== undefined && !(body instanceof Blob) && !(body instanceof FormData) && typeof body !== "string";
  if (isJson) headers["Content-Type"] = "application/json";
  else if (typeof body === "string") headers["Content-Type"] = "application/json";
  const r = await send(path, {
    method, headers,
    body: body === undefined ? undefined : isJson ? JSON.stringify(body) : (body as BodyInit),
  });
  if (r.status === 401 && retry && !path.startsWith("/auth/login")) {
    if (!(await refresh())) throw new ApiError(t("err.signIn"), 401);
    if (tenantId !== startedIn) throw new ApiError(t("err.business"), 409);
    return request<T>(method, path, body, false, key);
  }
  if (r.status === 204) return undefined as T;
  const type = r.headers.get("content-type") ?? "";
  if (!r.ok) {
    let msg = t("err.status", { status: r.status }), code: string | undefined, value: number | undefined;
    if (type.includes("json")) { const j = await r.json().catch(() => null); msg = j?.error ?? j?.title ?? msg; code = j?.code; value = j?.value ?? undefined; }
    // access was removed, or the plan or status changed: get the real session, so the screen shows it
    if ((code === "no_business" || code === "read_only") && tenantId === startedIn && startedIn) void refresh().catch(() => {});
    throw new ApiError(msg, r.status, code, value);
  }
  return (type.includes("json") ? r.json() : r.text()) as Promise<T>;
}

/**
 * Saves once (the server knows the key): a double click gets the answer of the first click, and the same form sent again after a lost connection
 * is not saved a second time. After a definite answer the key is forgotten, so saving the same thing again on purpose works. "It was saved already, but the
 * answer can't be shown" (access_...) keeps the key: pressing Save again must not save it twice.
 */
const unanswered = new Map<string, { key: string; at: number; running?: Promise<unknown> }>();
function post<T>(path: string, body: unknown): Promise<T> {
  if (path.startsWith("/auth/") || body instanceof Blob || body instanceof FormData || typeof body === "string") return request<T>("POST", path, body);
  const id = `${tenantId} ${path} ${JSON.stringify(body)}`;
  let o = unanswered.get(id);
  if (o?.running) return o.running as Promise<T>;
  if (!o || Date.now() - o.at > 10 * 60_000) o = { key: Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) => b.toString(16).padStart(2, "0")).join(""), at: Date.now() };
  const mine = o;
  unanswered.set(id, mine);
  const running = request<T>("POST", path, body, true, mine.key).then(
    (r) => { unanswered.delete(id); return r; },
    (e) => { if (e instanceof ApiError && e.status > 0 && e.status < 500 && !e.code?.startsWith("access_")) unanswered.delete(id); else mine.running = undefined; throw e; });
  mine.running = running;
  return running;
}

export const api = {
  get: <T = unknown>(p: string) => request<T>("GET", p),
  post: <T = unknown>(p: string, b?: unknown) => post<T>(p, b ?? {}),
  put: <T = unknown>(p: string, b: unknown) => request<T>("PUT", p, b),
  del: <T = unknown>(p: string, b?: unknown) => request<T>("DELETE", p, b),
  /** a question that saves nothing, so it needs no key */
  ask: <T = unknown>(p: string, b: unknown) => request<T>("POST", p, b),
  /** multipart upload — the browser sets the boundary header itself */
  upload: <T = unknown>(p: string, form: FormData) => request<T>("POST", p, form),
  refresh,
};

/** Downloads a file (CSV, SIF, JSON backup) with the auth header. */
export async function download(path: string) {
  const go = async (retry: boolean): Promise<void> => {
    const startedIn = tenantId;
    const r = await send(path, { headers: accessToken ? { Authorization: "Bearer " + accessToken } : {} });
    if (r.status === 401 && retry && (await refresh()) && tenantId === startedIn) return go(false);
    if (!r.ok) {
      const j = await r.json().catch(() => null);
      throw new ApiError(j?.error ?? t("err.download"), r.status);
    }
    const name = /filename\*?=(?:UTF-8'')?"?([^";]+)/i.exec(r.headers.get("content-disposition") ?? "")?.[1] ?? "download";
    const url = URL.createObjectURL(await r.blob());
    const a = Object.assign(document.createElement("a"), { href: url, download: decodeURIComponent(name) });
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  return go(true);
}

/** Builds a query string, skipping empty values. */
export function qs(params: Record<string, string | number | boolean | null | undefined>) {
  const p = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== "") p.set(k, String(v));
  const s = p.toString();
  return s ? "?" + s : "";
}
