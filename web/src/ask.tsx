/* Asks for a reason or a yes in one dialog, instead of the browser's own prompt. Used wherever a decision takes back money or passes a limit. */
import { useEffect, useRef, useState, type ReactNode } from "react";
import { ApiError, api, qs } from "./api";
import { t } from "./i18n";
import { MANAGERS, toastErr, useAuth } from "./lib";
import { APPROVERS } from "./nav";
import type { Role } from "./api";

interface Question { title: string; text?: ReactNode; /** the label of the reason; without it only yes or no */ reason?: string; min?: number; ok: string }
let show: ((q: Question & { done: (v: string | null) => void }) => void) | null = null;
/** The reason that was typed ("" for a plain yes), or null when the person cancelled. */
export const ask = (q: Question) => new Promise<string | null>((done) => { if (show) show({ ...q, done }); else done(null); });

export function AskHost() {
  const [q, setQ] = useState<(Question & { done: (v: string | null) => void }) | null>(null);
  const [v, setV] = useState("");
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => { show = (x) => { setV(""); setQ(x); }; return () => { show = null; }; }, []);
  useEffect(() => { if (q && !dialog.current?.open) dialog.current?.showModal(); }, [q]);
  if (!q) return null;
  const end = (x: string | null) => { dialog.current?.close(); q.done(x); setQ(null); };
  const min = q.reason ? q.min ?? 3 : 0;
  return (
    <dialog ref={dialog} className="palette noprint" aria-label={q.title} onCancel={(e) => { e.preventDefault(); end(null); }}>
      <form onSubmit={(e) => { e.preventDefault(); if (v.trim().length >= min) end(v.trim()); }}>
        <h2>{q.title}</h2>
        {q.text && <div style={{ margin: "10px 0" }}>{q.text}</div>}
        {q.reason && <label>{q.reason}<input autoFocus required minLength={min} maxLength={300} value={v} onChange={(e) => setV(e.target.value)} /></label>}
        <div className="row" style={{ marginTop: 12 }}><button className="btn" autoFocus={!q.reason} disabled={v.trim().length < min}>{q.ok}</button><button type="button" className="btn2" onClick={() => end(null)}>{t("ui.cancel")}</button></div>
      </form>
    </dialog>
  );
}

export const mayPass = (code: string | undefined, role: Role | null) => !!role && (code === "credit_block" ? MANAGERS : code === "credit_hold" ? APPROVERS : []).includes(role);

/**
 * Saves; when the credit limit or a hold stops it and this person may pass it, asks for the reason and tries once more with it.
 * Returns undefined when nothing was saved; the message is shown already.
 */
export async function saveWithCredit<T>(role: Role | null, save: (creditReason?: string) => Promise<T>): Promise<T | undefined> {
  try {
    try { return await save(); } catch (e) {
      if (!(e instanceof ApiError) || !mayPass(e.code, role)) throw e;
      const reason = await ask({ title: t("credit.title"), text: e.message, reason: t("credit.reason"), min: 10, ok: t("credit.save") });
      return reason === null ? undefined : await save(reason);
    }
  } catch (e) { toastErr(e); return undefined; }
}

/** Under the amounts of a new sale: how near the customer is to the limit. The server checks again when saving. */
export function CreditNote({ customerId, extra }: { customerId: string; extra: number }) {
  const { role } = useAuth();
  const [s, setS] = useState<{ key: string; state: string; message: string } | null>(null);
  const key = customerId ? `${customerId} ${extra}` : "";
  useEffect(() => {
    if (!key) return;
    let old = false;
    const wait = setTimeout(() => { api.get<{ state: string; message: string }>(`/customers/${customerId}/credit${qs({ extra: Math.max(0, extra) })}`).then((r) => { if (!old) setS({ key, ...r }); }).catch(() => {}); }, 350);
    return () => { old = true; clearTimeout(wait); };
  }, [key, customerId, extra]);
  if (!s || s.key !== key || !s.message) return null;
  const stop = s.state === "blocked" || s.state === "hold";
  return <div className={"wide " + (stop ? "err-box" : "note")} role="status" data-credit={s.state}>{s.message} {t(stop ? (mayPass(s.state === "hold" ? "credit_hold" : "credit_block", role) ? "credit.mayPass" : "credit.stop") : "credit.warn")}</div>;
}
