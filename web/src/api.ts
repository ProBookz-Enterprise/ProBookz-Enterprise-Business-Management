/* Small fetch client: adds the access token, refreshes it once on 401 (refresh token is an httpOnly cookie). */

const BASE = (import.meta.env.VITE_API_URL ?? "").replace(/\/$/, "") + "/api/v1";

let accessToken: string | null = null;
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
  businesses: Business[];
}

export class ApiError extends Error {
  constructor(message: string, public status: number) { super(message); }
}

export function setSessionListener(fn: (s: Session | null) => void) { onSession = fn; }
export function setToken(t: string | null) { accessToken = t; }

async function refresh(): Promise<boolean> {
  refreshing ??= (async () => {
    try {
      const r = await fetch(BASE + "/auth/refresh", { method: "POST", credentials: "include" });
      if (!r.ok) { accessToken = null; onSession?.(null); return false; }
      const j = await r.json();
      accessToken = j.accessToken;
      onSession?.(j.session);
      return true;
    } catch { return false; } finally { setTimeout(() => (refreshing = null), 0); }
  })();
  return refreshing;
}

export async function request<T = unknown>(method: string, path: string, body?: unknown, retry = true): Promise<T> {
  const headers: Record<string, string> = {};
  if (accessToken) headers.Authorization = "Bearer " + accessToken;
  const isJson = body !== undefined && !(body instanceof Blob) && !(body instanceof FormData) && typeof body !== "string";
  if (isJson) headers["Content-Type"] = "application/json";
  else if (typeof body === "string") headers["Content-Type"] = "application/json";
  const r = await fetch(BASE + path, {
    method, headers, credentials: "include",
    body: body === undefined ? undefined : isJson ? JSON.stringify(body) : (body as BodyInit),
  });
  if (r.status === 401 && retry && !path.startsWith("/auth/login")) {
    if (await refresh()) return request<T>(method, path, body, false);
    throw new ApiError("Please sign in again.", 401);
  }
  if (r.status === 204) return undefined as T;
  const type = r.headers.get("content-type") ?? "";
  if (!r.ok) {
    let msg = `Request failed (${r.status}).`;
    if (type.includes("json")) { const j = await r.json().catch(() => null); msg = j?.error ?? j?.title ?? msg; }
    throw new ApiError(msg, r.status);
  }
  return (type.includes("json") ? r.json() : r.text()) as Promise<T>;
}

export const api = {
  get: <T = unknown>(p: string) => request<T>("GET", p),
  post: <T = unknown>(p: string, b?: unknown) => request<T>("POST", p, b ?? {}),
  put: <T = unknown>(p: string, b: unknown) => request<T>("PUT", p, b),
  del: <T = unknown>(p: string) => request<T>("DELETE", p),
  /** multipart upload — the browser sets the boundary header itself */
  upload: <T = unknown>(p: string, form: FormData) => request<T>("POST", p, form),
  refresh,
};

/** Downloads a file (CSV, SIF, JSON backup) with the auth header. */
export async function download(path: string) {
  const go = async (retry: boolean): Promise<void> => {
    const r = await fetch(BASE + path, { headers: accessToken ? { Authorization: "Bearer " + accessToken } : {}, credentials: "include" });
    if (r.status === 401 && retry && (await refresh())) return go(false);
    if (!r.ok) {
      const j = await r.json().catch(() => null);
      throw new ApiError(j?.error ?? "Download failed.", r.status);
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
