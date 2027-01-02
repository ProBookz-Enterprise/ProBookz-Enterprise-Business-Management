/* Reusable UI pieces: layout blocks, tables, form fields, generic record form. */
import { useState, type FormEvent, type ReactNode } from "react";
import { t } from "./i18n";
import { Icon, type IconName } from "./icons";
import { fmtDate, money, setQuery, monthStart, todayStr, useAuth, useLookups, useRoute } from "./lib";
import { placeOf } from "./nav";

/** The title of every page, with its place in the menu above it. `at` names the menu page when the address alone does not say it. */
export function Page({ title, sub, at, actions, children }: { title: string; sub?: ReactNode; at?: string; actions?: ReactNode; children: ReactNode }) {
  const { parts, query } = useRoute();
  const { biz, allows } = useAuth();
  const [path, q] = (at ?? "").split("?");
  const place = placeOf(at ? path.split("/").filter(Boolean) : parts, at ? new URLSearchParams(q) : query);
  const top = !at && !!place?.top;
  const about = sub ?? (top && place.item.about ? t(place.item.about) : null);
  return (
    <div className="page">
      {biz && place?.group.label && <nav className="crumb noprint" aria-label={t("nav.path")}>
        <a href="#/">{t("nav.dashboard")}</a><span>{t(place.group.label)}</span>
        {top || !allows(place.item) ? <span>{t(place.item.label)}</span> : <a href={"#" + place.item.to}>{t(place.item.label)}</a>}
      </nav>}
      <div className="page-head"><div><h1>{title}</h1>{about && <p className="noprint">{about}</p>}</div>{actions && <div className="row noprint">{actions}</div>}</div>
      {children}
    </div>
  );
}
/** "Nexa Typing Services" → NT */
export const initials = (name: string) => name.split(/\s+/).map((w) => w.replace(/[^\p{L}\p{N}]/gu, "")[0]).filter(Boolean).slice(0, 2).join("").toUpperCase();
/** A row of facts above a table or document; the values come from the page, nothing is worked out here. */
export const Facts = ({ items, className = "" }: { items: [string, ReactNode][]; className?: string }) => <div className={"facts " + className}>{items.map(([l, v]) => <div key={l}><small>{l}</small><b>{v}</b></div>)}</div>;
/** Takes back the filters of the address; only there when one is set. */
export function ClearFilters({ keys }: { keys: string[] }) {
  const { query } = useRoute();
  return keys.some((k) => query.get(k)) ? <button type="button" className="lnk" onClick={() => setQuery(Object.fromEntries(keys.map((k) => [k, null])))}>{t("ui.clearFilters")}</button> : null;
}
/** `sub` is a short line under the title: what the block covers, or for which period. */
export const Card = ({ title, sub, children, actions, className }: { title?: ReactNode; sub?: ReactNode; children: ReactNode; actions?: ReactNode; className?: string }) => (
  <section className={"card " + (className ?? "")}>
    {(title || actions) && <div className="card-head">{title && <div><h2>{title}</h2>{sub && <p>{sub}</p>}</div>}{actions && <div className="row noprint">{actions}</div>}</div>}
    {children}
  </section>
);
export const Loading = () => <div className="muted pad loading" role="status">{t("ui.loading")}</div>;
export const ErrorBox = ({ error }: { error: string }) => <div className="err-box" role="alert">{error}</div>;
export const Empty = ({ text = t("ui.empty") }: { text?: string }) => <div className="muted pad empty"><Icon name="empty" />{text}</div>;
export const Money = ({ v, className }: { v: number | null | undefined; className?: string }) => <span className={"num " + (className ?? "") + ((v ?? 0) < 0 ? " neg" : "")}>{money(v)}</span>;
export const D = ({ v }: { v: string | null | undefined }) => <span className="nowrap">{fmtDate(v)}</span>;
export function Badge({ text, tone = "grey" }: { text: string; tone?: "green" | "red" | "amber" | "blue" | "grey" }) {
  return <span className={"badge " + tone}>{text}</span>;
}
/** The currency of the business in front of an amount; counts and dates stay as they are. */
export function Figure({ value }: { value: ReactNode }) {
  const currency = useLookups()?.settings.currency;
  return <>{currency && isMoney(value) && <><small className="cur">{currency}</small> </>}{value}</>;
}
const isMoney = (v: ReactNode): v is string => typeof v === "string" && /^-?[\d,]+\.\d\d$/.test(v);
/** One key figure. Ink for every amount; only a negative one, and `red` (money that goes out or is owed by us), has a colour of its own. */
export const Stat = ({ label, value, tone, sub, to }: { label: string; value: ReactNode; tone?: string; sub?: ReactNode; /** the page behind this figure */ to?: string }) => (
  <div className={"stat " + (isMoney(value) && value.startsWith("-") ? "red" : value === "0.00" ? "" : tone ?? "")}><div className="stat-label">{to ? <a href={"#" + to}>{label}</a> : label}</div><div className="stat-value"><Figure value={value} /></div>{sub && <div className="stat-sub">{sub}</div>}</div>
);
/** Smaller figures in one strip: counts and the second row of a dashboard. */
export const Strip = ({ items }: { items: { icon: IconName; label: string; value: ReactNode; sub?: ReactNode }[] }) => items.length ? (
  <div className="strip">{items.map((i) => <div key={i.label}><span className="tile"><Icon name={i.icon} /></span><div><small>{i.label}</small><b className="stat-value"><Figure value={i.value} /></b></div>{i.sub && <div className="stat-sub">{i.sub}</div>}</div>)}</div>
) : null;
/** The frame of the pages before sign-in: product name above one card. */
export const AuthFrame = ({ children }: { children: ReactNode }) => <div className="auth"><div className="auth-in"><Brand />{children}</div></div>;
export const Brand = () => <div className="brand"><span className="mark" aria-hidden="true">P.</span><div><strong>{t("app.name")}</strong><small>{t("app.edition")}</small></div></div>;

export interface Col<T> { h: string; r?: boolean; c: (row: T) => ReactNode; total?: (rows: T[]) => number }
export function Table<T>({ cols, rows, empty, rowKey, onRow, className }: { className?: string; cols: Col<T>[]; rows: T[] | undefined; empty?: string; rowKey?: (r: T, i: number) => string; onRow?: (r: T) => void }) {
  if (!rows) return <Loading />;
  if (rows.length === 0) return <Empty text={empty} />;
  const hasTotals = cols.some((c) => c.total);
  return (
    <div className="table-wrap">
      <table className={className}>
        <thead><tr>{cols.map((c, i) => <th key={i} className={c.r ? "r" : ""}>{c.h}</th>)}</tr></thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={rowKey ? rowKey(r, i) : i} className={onRow ? "click" : ""} onClick={onRow ? () => onRow(r) : undefined}
              tabIndex={onRow ? 0 : undefined} onKeyDown={onRow ? (e) => { if (e.key === "Enter" && e.target === e.currentTarget) { e.preventDefault(); onRow(r); } } : undefined}>
              {cols.map((c, j) => <td key={j} className={c.r ? "r" : ""}>{c.c(r)}</td>)}
            </tr>
          ))}
        </tbody>
        {hasTotals && (
          <tfoot><tr>{cols.map((c, j) => <td key={j} className={c.r ? "r" : ""}>{c.total ? <Money v={c.total(rows)} /> : j === 0 ? t("ui.total") : ""}</td>)}</tr></tfoot>
        )}
      </table>
    </div>
  );
}
export const sum = <T,>(rows: T[], f: (r: T) => number) => rows.reduce((a, r) => a + (Number(f(r)) || 0), 0);

export function Tabs({ tabs, value, onChange }: { tabs: [string, string][]; value: string; onChange: (v: string) => void }) {
  return <div className="tabs noprint">{tabs.map(([k, l]) => <button key={k} type="button" className={k === value ? "on" : ""} aria-pressed={k === value} onClick={() => onChange(k)}>{l}</button>)}</div>;
}

/** From / to filter kept in the URL (?from=&to=). */
export function useRange(defFrom = monthStart(), defTo = todayStr()) {
  const { query } = useRoute();
  return { from: query.get("from") ?? defFrom, to: query.get("to") ?? defTo };
}
export function RangeFilter({ from, to, children }: { from: string; to: string; children?: ReactNode }) {
  return (
    <div className="row filters noprint">
      <label>{t("ui.from")} <input type="date" value={from} onChange={(e) => setQuery({ from: e.target.value })} /></label>
      <label>{t("ui.to")} <input type="date" value={to} onChange={(e) => setQuery({ to: e.target.value })} /></label>
      {children}
    </div>
  );
}

/** for a period that has ended: the figures come from the entries of today (GAP-082) */
export const LookBack = ({ to }: { to: string }) => to && to < todayStr() ? <p className="muted small lookback">{t("ui.lookback")}</p> : null;

// ---------------- form fields ----------------
/** value, text, and true when it is only shown for old data and can't be chosen */
export type Opt = [string, string, boolean?];
export interface FieldSpec {
  k: string; l: string;
  t?: "text" | "number" | "date" | "select" | "check" | "textarea" | "list" | "multi" | "email" | "month";
  o?: Opt[]; req?: boolean; blank?: string; help?: string; wide?: boolean; step?: string; nullable?: boolean;
}

/** The name of a field that must be filled. */
export const Must = ({ children }: { children: ReactNode }) => <span className="lbl">{children}<b className="req" title={t("ui.required")}>*</b></span>;
/** A heading between the fields of a long form. */
export const Part = ({ children }: { children: ReactNode }) => <h3 className="form-part">{children}</h3>;

export function Field({ f, value, onChange }: { f: FieldSpec; value: unknown; onChange: (v: unknown) => void }) {
  const kind = f.t ?? "text";
  const label = <span className="lbl">{f.l}{f.req && <b className="req">*</b>}</span>;
  if (kind === "check") return <label className="check"><input type="checkbox" checked={!!value} onChange={(e) => onChange(e.target.checked)} /> {f.l}</label>;
  if (kind === "select")
    return (
      <label className={f.wide ? "wide" : ""}>{label}
        <select value={(value as string) ?? ""} required={f.req} onChange={(e) => onChange(e.target.value || null)}>
          {(f.blank !== undefined || !f.req) && <option value="">{f.blank ?? "—"}</option>}
          {f.req && f.blank === undefined && !value && <option value="">{t("ui.choose")}</option>}
          {(f.o ?? []).map(([v, l, off]) => (!off || v === value) && <option key={v} value={v}>{l}</option>)}
        </select>
        {f.help && <small className="muted">{f.help}</small>}
      </label>
    );
  if (kind === "multi") {
    const set = new Set((value as string[]) ?? []);
    return (
      <div className="wide multi">{label}
        <div className="multi-box">
          {(f.o ?? []).filter(([v, , off]) => !off || set.has(v)).map(([v, l]) => (
            <label key={v} className="check"><input type="checkbox" checked={set.has(v)} onChange={(e) => { const n = new Set(set); if (e.target.checked) n.add(v); else n.delete(v); onChange([...n]); }} /> {l}</label>
          ))}
        </div>
      </div>
    );
  }
  if (kind === "textarea" || kind === "list")
    return (
      <label className="wide">{label}
        <textarea rows={kind === "list" ? 3 : 3} value={kind === "list" ? ((value as string[]) ?? []).join("\n") : ((value as string) ?? "")}
          onChange={(e) => onChange(kind === "list" ? e.target.value.split("\n") : e.target.value)} />
        {f.help && <small className="muted">{f.help}</small>}
      </label>
    );
  return (
    <label className={f.wide ? "wide" : ""}>{label}
      <input type={kind} step={kind === "number" ? f.step ?? "0.01" : undefined} required={f.req}
        value={value === null || value === undefined ? "" : String(value)}
        onChange={(e) => onChange(kind === "number" ? (e.target.value === "" ? null : Number(e.target.value)) : kind === "date" || kind === "month" ? e.target.value || null : e.target.value)} />
      {f.help && <small className="muted">{f.help}</small>}
    </label>
  );
}

/** Generic form for one object, driven by field specs. */
export function RecordForm<T extends Record<string, unknown>>({ fields, initial, onSubmit, submitLabel = t("ui.save"), onCancel, cols = 3 }: {
  fields: FieldSpec[]; initial: T; onSubmit: (v: T) => Promise<unknown> | void; submitLabel?: string; onCancel?: () => void; cols?: number;
}) {
  const [v, setV] = useState<T>(initial);
  const [busy, setBusy] = useState(false);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      const clean = { ...v } as Record<string, unknown>;
      for (const f of fields) {
        if (f.t === "list" && Array.isArray(clean[f.k])) clean[f.k] = (clean[f.k] as string[]).map((x) => x.trim()).filter(Boolean);
        if (f.t === "number" && (clean[f.k] === null || clean[f.k] === undefined) && !f.nullable) clean[f.k] = 0; // API number fields are not nullable unless marked
      }
      await onSubmit(clean as T);
    } finally { setBusy(false); }
  };
  return (
    <form onSubmit={submit} className={"form g" + cols}>
      {fields.map((f) => <Field key={f.k} f={f} value={v[f.k]} onChange={(x) => setV((o) => ({ ...o, [f.k]: x }))} />)}
      <div className="wide row">
        <button className="btn" disabled={busy}>{busy ? t("ui.saving") : submitLabel}</button>
        {onCancel && <button type="button" className="btn2" onClick={onCancel}>{t("ui.cancel")}</button>}
      </div>
    </form>
  );
}

export function ConfirmButton({ label, confirm, onClick, className = "lnk red" }: { label: string; confirm: string; onClick: () => void; className?: string }) {
  return <button type="button" className={className} onClick={(e) => { e.stopPropagation(); if (window.confirm(confirm)) onClick(); }}>{label}</button>;
}

export const opts = <T extends { id: string; name: string; archived?: boolean },>(list: T[] | undefined): Opt[] => (list ?? []).map((x) => [x.id, x.archived ? x.name + " (archived)" : x.name, x.archived]);
export const kv = (...values: string[]): Opt[] => values.map((v) => [v, v.replace(/_/g, " ").replace(/^\w/, (c) => c.toUpperCase())]);
