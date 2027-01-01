/* Bulk entry: type, paste or import many jobs, check them, save the good ones and keep the others on the screen. */
import { memo, useCallback, useEffect, useRef, useState, type ClipboardEvent, type KeyboardEvent } from "react";
import { ApiError, api, download } from "../api";
import { ask, mayPass } from "../ask";
import { t } from "../i18n";
import type { Key } from "../locales/en";
import { MANAGERS, act, fmtDT, live, money, num, serviceNames, setQuery, toastErr, toastOk, todayStr, useApi, useAuth, useLookups, useRoute, type Lookups } from "../lib";
import { Badge, Card, ErrorBox, Facts, Loading, Page, Table, Tabs } from "../ui";
import { parseTable } from "./Opening";
import { useRuleAnswer } from "./Rules";
import { differs, ruled, useEmployees, type Employee } from "./Sales";

type Draft = {
  key: number; date: string; customerId: string; application: string; applicationNo: string; amount: number; cashBookId: string; agentId: string; cusDiscount: number; serviceCharge: number;
  agentCommission: number; agentFee: number; staffId: string; beneficiaryId: string; vat: boolean; repeat: boolean;
  /** something was typed as date, pasted or read from a file; the date we fill in ourselves does not count */
  given: boolean;
  /** what the file said and nobody could find in the lists; the row can't be saved until it is chosen */
  unknown: Partial<Record<Field, string>>;
};
type Field = "date" | "customerId" | "application" | "applicationNo" | "amount" | "cashBookId" | "agentId" | "serviceCharge" | "cusDiscount" | "agentCommission" | "agentFee" | "staffId" | "vat" | "beneficiaryId";
interface Result { row: number; state: "ok" | "saved" | "error" | "repeat"; txnNo: string; problems: string[]; warnings: string[]; customerTotal: number }
interface Credit { customerId: string; name: string; state: string; message: string; mayPass: boolean }
interface Preview { rows: Result[]; credit: Credit[]; totals: { sent: number; good: number; errors: number; repeats: number; amount: number; serviceCharge: number; vat: number; customerTotal: number } }

/** The columns on the screen, in a pasted block and in the import file. */
const FIELDS: [Field, string][] = [["date", "date"], ["customerId", "customer"], ["application", "service"], ["applicationNo", "application_no"], ["amount", "govt_fee"], ["cashBookId", "paid_from"], ["agentId", "agent"],
  ["serviceCharge", "service_charge"], ["cusDiscount", "discount"], ["agentCommission", "commission"], ["agentFee", "agent_fee"], ["staffId", "staff"], ["vat", "vat"], ["beneficiaryId", "employee"]];
const MONEY: Field[] = ["amount", "serviceCharge", "cusDiscount", "agentCommission", "agentFee"];
let nextKey = 1;
const blank = (date = todayStr()): Draft => ({ key: nextKey++, date, customerId: "", application: "", applicationNo: "", amount: 0, cashBookId: "", agentId: "", cusDiscount: 0, serviceCharge: 0, agentCommission: 0, agentFee: 0, staffId: "", beneficiaryId: "", vat: true, repeat: false, given: false, unknown: {} });
const blanks = (n: number, date?: string) => Array.from({ length: n }, () => blank(date));
/** The same rule as the server: a row counts as soon as one field of it is filled, so a half finished row is never skipped. */
const filled = (r: Draft) => !!(r.given || !r.vat || r.customerId || r.cashBookId || r.agentId || r.staffId || r.beneficiaryId || r.application.trim() || r.applicationNo.trim() || MONEY.some((k) => r[k]) || Object.keys(r.unknown).length);
const label = (f: Field) => t(`bulk.${f}` as Key);

/** "1,250.50" → 1250.5; NaN when it is not an amount. */
const amount = (s: string) => /^-?(\d+|\d{1,3}(,\d{3})+)(\.\d+)?$/.test(s) ? Number(s.replace(/,/g, "")) : NaN;
/** 2026-12-31, or day first as written in the UAE: 31/12/2026. Null when it is not a day of the calendar. */
const day = (s: string) => {
  const iso = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(s), dmy = /^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})$/.exec(s);
  const [y, m, d] = iso ? [iso[1], iso[2], iso[3]] : dmy ? [dmy[3], dmy[2], dmy[1]] : [];
  if (!y) return null;
  const x = `${y}-${m!.padStart(2, "0")}-${d!.padStart(2, "0")}`;
  const real = new Date(x + "T00:00:00Z");
  return Number.isNaN(real.getTime()) || real.toISOString().slice(0, 10) !== x ? null : x;
};

/** Puts one text into one cell. A name that is missing, archived or used twice is kept as "not found" and shown; it is never dropped or guessed. */
function put(r: Draft, f: Field, text: string, lk: Lookups, employees: Employee[]): Draft {
  const s = text.trim(), next = { ...r, given: r.given || s !== "", unknown: { ...r.unknown } };
  delete next.unknown[f];
  const no = () => { next.unknown[f] = s; };
  const name = (list: { id: string; name: string }[]) => { const hits = list.filter((x) => x.name.trim().toLowerCase() === s.toLowerCase()); return hits.length === 1 ? hits[0].id : (no(), ""); };
  if (f === "date") { const d = s && day(s); if (s && !d) no(); next.date = d || ""; } // no date in the file: ask for it, never take today's
  else if (f === "application" || f === "applicationNo") next[f] = s;
  else if (f === "vat") { const yes = ["", "yes", "y", "true", "1", "on"].includes(s.toLowerCase()); if (!yes && !["no", "n", "false", "0", "off"].includes(s.toLowerCase())) no(); next.vat = yes; }
  else if (MONEY.includes(f)) { const n = s === "" ? 0 : amount(s); if (Number.isNaN(n)) { no(); next[f as "amount"] = 0; } else next[f as "amount"] = n; }
  else if (!s) next[f as "agentId"] = "";
  else next[f as "agentId"] = name(f === "customerId" ? live(lk.customers) : f === "agentId" ? live(lk.agents) : f === "cashBookId" ? live(lk.cashBooks) : f === "staffId" ? live(lk.staff) : employees.filter((e) => !e.archivedAt));
  return next;
}

/** Typed rows stay while the person looks at another page; they belong to one business. */
let kept: { tenant: string; rows: Draft[]; file: { name: string; text: string } | null } | null = null;

export function BulkEntry() {
  const { query } = useRoute();
  const tab = query.get("tab") ?? "entry";
  return (
    <Page title={t("nav.bulk")}>
      <Tabs value={tab} onChange={(v) => setQuery({ tab: v === "entry" ? null : v, archived: null })} tabs={[["entry", t("bulk.tabEntry")], ["saved", t("bulk.tabSaved")]]} />
      {tab === "saved" ? <Batches /> : <Entry />}
    </Page>
  );
}

function Entry() {
  const { can, has, biz, role } = useAuth();
  const tenant = biz?.tenantId ?? "";
  const lk = useLookups();
  const employees = useEmployees(has("documents"));
  const [rows, setAll] = useState<Draft[]>(() => (kept?.tenant === tenant ? kept.rows : blanks(8)));
  const [file, setFile] = useState(() => (kept?.tenant === tenant ? kept.file : null));
  const [reason, setReason] = useState("");
  const [preview, setPreview] = useState<Preview | null>(null);
  /** results by row key, so they stay with their row when others are removed */
  const [found, setFound] = useState<Map<number, Result>>(new Map());
  const [busy, setBusy] = useState(false);
  const table = useRef<HTMLTableElement>(null), lastBad = useRef(-1);
  useEffect(() => { kept = { tenant, rows, file }; }, [tenant, rows, file]);
  const rowsNow = useRef(rows); rowsNow.current = rows;

  // every edit makes the check old; the row that was edited loses its result
  const edit = useCallback((key: number, p: Partial<Draft>) => {
    setAll((rs) => rs.map((r) => {
      if (r.key !== key) return r;
      const unknown = { ...r.unknown }; for (const k of Object.keys(p)) delete unknown[k as Field];
      return { ...r, given: p.date === undefined ? r.given : p.date !== "", ...p, unknown };
    }));
    setPreview(null);
    setFound((f) => { if (!f.has(key)) return f; const n = new Map(f); n.delete(key); return n; });
  }, []);
  const remove = useCallback((key: number) => { setAll((rs) => (rs.length > 1 ? rs.filter((r) => r.key !== key) : blanks(1))); setPreview(null); }, []);
  if (!lk) return <Loading />;
  const auto = lk.settings.autoRules, locked = auto && !can(...MANAGERS), withEmployee = has("documents");
  const replace = (next: Draft[]) => { setAll(next); setPreview(null); setFound(new Map()); };

  const body = (list: Draft[], creditReason?: string) => ({
    rows: list.map((row) => { const { key: _k, unknown, ...r } = row, started = filled(row); return {
      ...r, given: started, date: (started && r.date) || null, customerId: r.customerId || null, cashBookId: r.cashBookId || null, agentId: r.agentId || null, staffId: r.staffId || null, beneficiaryId: r.beneficiaryId || null, overrideReason: reason.trim() || null,
      unknown: Object.entries(unknown).map(([f, s]) => `${label(f as Field)} “${s}”`).join(", ") || null,
    }; }),
    name: file?.name ?? null, original: file?.text ?? null, creditReason: creditReason ?? null,
  });
  const keep = (list: Draft[], results: Result[]) => setFound(new Map(results.map((r) => [list[r.row - 1].key, r])));

  const check = async (list: Draft[], creditReason?: string) => {
    const p = await api.ask<Preview>("/bulk-entry/preview", { ...body(list, creditReason), original: null });
    setPreview(p); keep(list, p.rows);
    return p;
  };
  /** Up to the last filled row, with the empty ones between, so that "row 5" is row 5 on the screen; the server skips the empty ones. */
  const sent = () => { const all = rowsNow.current; return all.slice(0, all.findLastIndex(filled) + 1); };
  const doCheck = async () => {
    const list = sent();
    if (!list.length) { toastErr(new Error(t("bulk.nothing"))); return; }
    setBusy(true);
    try { await check(list); } catch (e) { toastErr(e); } finally { setBusy(false); }
  };

  /** Checks first. Rows with a problem stop the first click; "save the good ones" saves the others and leaves these here. */
  const save = async (onlyGood = false) => {
    const list = sent();
    if (!list.length) { toastErr(new Error(t("bulk.nothing"))); return; }
    setBusy(true);
    try {
      let p = await check(list), creditReason: string | undefined;
      const stop = p.credit.filter((c) => c.state === "blocked" || c.state === "hold");
      if (stop.length && stop.every((c) => mayPass(c.state === "hold" ? "credit_hold" : "credit_block", role)) && !onlyGood) {
        const why = await ask({ title: t("credit.title"), text: stop.map((c) => <div key={c.customerId}>{c.message}</div>), reason: t("credit.reason"), min: 10, ok: t("credit.save") });
        if (why === null) return;
        creditReason = why;
        p = await check(list, why);
      }
      if ((p.totals.errors || p.totals.repeats) && !onlyGood) { toastErr(new Error(t("bulk.fix", { n: p.totals.errors + p.totals.repeats }))); return; }
      if (!p.totals.good) { toastErr(new Error(t("bulk.noneGood"))); return; }
      const losses = p.rows.filter((r) => r.state === "ok" && r.warnings.some((w) => w.startsWith("This job loses")));
      if (losses.length && (await ask({ title: t("bulk.lossTitle", { n: losses.length }), text: losses.slice(0, 8).map((r) => <div key={r.row}>{t("bulk.rowText", { n: r.row })} {list[r.row - 1].application}: {r.warnings.join(" ")}</div>), ok: t("bulk.saveAnyway") })) === null) return;
      const r = await api.post<{ saved: number; batchNo: string; rows: Result[] }>("/bulk-entry/save", { ...body(list, creditReason), onlyGood });
      const refused = new Set(r.rows.filter((x) => x.state !== "saved").map((x) => list[x.row - 1].key)), left = list.filter((x) => refused.has(x.key));
      setAll([...left, ...blanks(Math.max(0, 8 - left.length), list[0].date || undefined)]);
      setFound(new Map(r.rows.filter((x) => x.state !== "saved").map((x) => [list[x.row - 1].key, x])));
      setPreview(null); setReason("");
      if (!left.length) setFile(null);
      toastOk(left.length ? t("bulk.savedSome", { n: r.saved, left: left.length, no: r.batchNo }) : t("bulk.saved", { n: r.saved, no: r.batchNo }));
    } catch (e) { toastErr(e instanceof ApiError ? e : new Error(String(e))); } finally { setBusy(false); }
  };

  // ---------- file, paste and keyboard ----------
  const template = () => {
    const line = `${todayStr()},Example customer,Visa renewal,APP-001,300,Cash,,100,0,0,0,,yes,`;
    const url = URL.createObjectURL(new Blob(["\uFEFF" + [FIELDS.map((f) => f[1]).join(","), line].join("\r\n")], { type: "text/csv" }));
    Object.assign(document.createElement("a"), { href: url, download: "bulk-entry-template.csv" }).click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  const importFile = async (f: File) => {
    if (f.size > 1_500_000 || /\.xlsx?$/i.test(f.name)) { toastErr(new Error(t(f.size > 1_500_000 ? "bulk.tooLarge" : "bulk.notCsv"))); return; }
    const text = await f.text();
    const [head, ...list] = parseTable(text);
    const names = (head ?? []).map((x) => x.toLowerCase().replace(/[ .-]+/g, "_"));
    const at = FIELDS.map(([, h]) => names.indexOf(h));
    const strange = names.filter((n) => n && !FIELDS.some(([, h]) => h === n));
    if (at[1] < 0 || at[2] < 0 || strange.length) { toastErr(new Error(strange.length && at[1] >= 0 ? t("bulk.strangeColumn", { name: strange[0] }) : t("bulk.badFile"))); return; }
    if (list.length > 1000) { toastErr(new Error(t("bulk.tooMany"))); return; }
    const made = list.map((cells) => { let r = blank(); FIELDS.forEach(([k], i) => { if (at[i] >= 0) r = put(r, k, cells[at[i]] ?? "", lk, employees); }); return r; });
    replace([...rowsNow.current.filter(filled), ...made]);
    setFile({ name: f.name, text });
    toastOk(t("bulk.imported", { n: made.length }));
  };
  const cell = (e: HTMLElement) => { const td = e.closest("[data-f]"), tr = e.closest("tr"); return td && tr ? { f: td.getAttribute("data-f") as Field, i: Number(tr.getAttribute("data-i")) } : null; };
  // a block copied from Excel fills the cells to the right and below
  const paste = (e: ClipboardEvent) => {
    const text = e.clipboardData.getData("text/plain"), c = cell(e.target as HTMLElement);
    if (!c || !/[\t\n]/.test(text.trim())) return;
    e.preventDefault();
    const block = parseTable(text, "\t"), columns = FIELDS.map((x) => x[0]).filter((k) => k !== "beneficiaryId" || withEmployee), start = columns.indexOf(c.f);
    const next = [...rows, ...blanks(Math.max(0, c.i + block.length - rows.length), rows[0]?.date)];
    if (next.length > 1000) { toastErr(new Error(t("bulk.tooMany"))); return; }
    block.forEach((line, y) => { let r = next[c.i + y]; line.forEach((v, x) => { const k = columns[start + x]; if (k) r = put(r, k, v, lk, employees); }); next[c.i + y] = r; });
    replace(next);
  };
  const focus = (i: number, f: Field) => setTimeout(() => { const x = table.current?.querySelector<HTMLInputElement>(`tr[data-i="${i}"] [data-f="${f}"] :is(input, select)`); x?.focus(); if (x?.type === "number" || x?.type === "text") x.select(); }, 0);
  const keys = (e: KeyboardEvent) => {
    const target = e.target as HTMLInputElement, c = cell(target);
    if (!c) return;
    const move = (d: number) => { e.preventDefault(); if (c.i + d < 0) return; if (c.i + d >= rows.length) setAll((rs) => [...rs, blank(rs[rs.length - 1]?.date)]); focus(c.i + d, c.f); };
    if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); void save(); }
    else if (e.key === "Enter") move(e.shiftKey ? -1 : 1);
    // in a number box the arrows would change the amount; here they only move
    else if ((e.key === "ArrowDown" || e.key === "ArrowUp") && target.type === "number") move(e.key === "ArrowDown" ? 1 : -1);
    else if (e.key.toLowerCase() === "d" && (e.ctrlKey || e.metaKey) && c.i > 0) { e.preventDefault(); const up = rows[c.i - 1]; if (!(locked && MONEY.includes(c.f) && c.f !== "amount" && c.f !== "serviceCharge")) edit(rows[c.i].key, { [c.f]: up[c.f] } as Partial<Draft>); }
  };

  const typed = rows.filter(filled).length;
  const bad = rows.flatMap((r, i) => (["error", "repeat"].includes(found.get(r.key)?.state ?? "") || Object.keys(r.unknown).length ? [i] : []));
  /** Goes to the next row with a problem, and starts again at the first one. */
  const nextBad = () => {
    const at = Number(document.activeElement?.closest("tr[data-i]")?.getAttribute("data-i") ?? lastBad.current), i = bad.find((x) => x > at) ?? bad[0];
    lastBad.current = i; focus(i, "customerId");
  };
  return (
    <>
    <Facts items={[[t("bulk.factRows"), typed], [t("bulk.factCheck"), preview ? t("bulk.factChecked", { good: preview.totals.good, wrong: preview.totals.errors + preview.totals.repeats }) : t("bulk.factNotChecked")], [t("bulk.factSource"), file?.name ?? t("bulk.factTyped")]]} />
    <Card title={t("bulk.title")} actions={<>
      <button className="btn2" onClick={template}>{t("bulk.template")}</button>
      <label className="btn2 file">{t("bulk.import")}<input type="file" accept=".csv,.txt,text/csv" onChange={(e) => { const f = e.target.files?.[0]; if (f) void importFile(f).catch(toastErr); e.target.value = ""; }} /></label>
      <button className="btn2" disabled={busy} onClick={doCheck}>{t("bulk.check")}</button>
      <button className="btn" disabled={busy} onClick={() => save()}>{t("bulk.saveAll")}</button>
    </>}>
      <p className="muted small">{t("bulk.help")}</p>
      {file && <p className="note">{t("bulk.fromFile", { name: file.name })} <button className="lnk red" onClick={() => setFile(null)}>{t("bulk.forgetFile")}</button></p>}
      {auto && !locked && <label>{t("rule.bulkReason")}<input value={reason} onChange={(e) => setReason(e.target.value)} /></label>}
      {preview && <Summary p={preview} busy={busy} saveGood={() => save(true)} />}
      <div className="table-wrap sheet" onPaste={paste} onKeyDown={keys}>
        <table className="lines bulk" ref={table}>
          <thead><tr><th>#</th>{FIELDS.filter(([f]) => f !== "beneficiaryId" || withEmployee).map(([f]) => <th key={f}>{label(f)}</th>)}{auto && <th>{t("rule.byRule")}</th>}<th>{t("bulk.result")}</th><th></th></tr></thead>
          <tbody>{rows.map((r, i) => <Row key={r.key} i={i} r={r} lk={lk} employees={employees} withEmployee={withEmployee} locked={locked} auto={auto} result={found.get(r.key)} edit={edit} remove={remove} />)}</tbody>
        </table>
        <datalist id="bulk-services">{serviceNames(lk).map((s) => <option key={s} value={s} />)}</datalist>
      </div>
      <div className="row">
        <button className="btn2 sm" onClick={() => setAll([...rows, ...blanks(5, rows[0]?.date)])}>{t("bulk.add5")}</button>
        <button className="btn2 sm" onClick={() => setAll([...rows, ...blanks(50, rows[0]?.date)])}>{t("bulk.add50")}</button>
        <button className="lnk red" onClick={async () => { if (!typed || (await ask({ title: t("bulk.clear"), text: t("bulk.clearAsk", { n: typed }), ok: t("bulk.clear") })) !== null) { replace(blanks(8)); setFile(null); } }}>{t("bulk.clear")}</button>
        {bad.length > 0 && <button className="btn2 sm" onClick={nextBad}>{t("bulk.nextBad", { n: bad.length })}</button>}
        <span className="muted small">{t("bulk.typed", { n: typed })} {t("bulk.keys")}</span>
      </div>
    </Card>
    </>
  );
}

function Summary({ p, busy, saveGood }: { p: Preview; busy: boolean; saveGood: () => void }) {
  const wrong = p.totals.errors + p.totals.repeats;
  return (
    <div role="status">
      <div className={wrong ? "err-box" : "note"}>
        {t("bulk.checked", { sent: p.totals.sent, good: p.totals.good, errors: p.totals.errors, repeats: p.totals.repeats, total: money(p.totals.customerTotal) })}
        {wrong > 0 && p.totals.good > 0 && <> <button className="btn2 sm" disabled={busy} onClick={saveGood}>{t("bulk.saveGood", { n: p.totals.good })}</button></>}
      </div>
      {p.credit.map((c) => <div key={c.customerId} className={c.state === "blocked" || c.state === "hold" ? "err-box" : "note"}>{c.message}</div>)}
    </div>
  );
}

/** Asks the rules for one row and fills it; shows only what went wrong. */
function BulkRule({ r, fill }: { r: Draft; fill: (p: Partial<Draft>) => void }) {
  const a = useRuleAnswer(true, { service: r.application, amount: r.amount, date: r.date, agentId: r.agentId || null, customerId: r.customerId || null });
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useEffect(() => { if (a && !a.problem) fill({ ...ruled(a), serviceCharge: a.serviceCharge ?? r.serviceCharge }); }, [a]);
  return a?.problem ? <span className="neg small">{a.problem}</span> : a && differs(a, r) ? <Badge text={t("rule.changed")} tone="amber" /> : a ? <span className="small muted">{a.service}</span> : null;
}

/** One row; it is drawn again only when its own data changes, so typing stays quick with hundreds of rows. */
const Row = memo(function Row({ i, r, lk, employees, withEmployee, locked, auto, result, edit, remove }: {
  i: number; r: Draft; lk: Lookups; employees: Employee[]; withEmployee: boolean; locked: boolean; auto: boolean; result: Result | undefined; edit: (key: number, p: Partial<Draft>) => void; remove: (key: number) => void;
}) {
  const set = (p: Partial<Draft>) => edit(r.key, p);
  const bad = (f: Field) => r.unknown[f] !== undefined || undefined;
  const name = (f: Field) => `${label(f)} ${i + 1}`;
  const choose = (f: "customerId" | "cashBookId" | "agentId" | "staffId", list: { id: string; name: string }[]) => (
    <td data-f={f}><select aria-label={name(f)} aria-invalid={bad(f)} value={r[f]} onChange={(e) => set(f === "customerId" ? { customerId: e.target.value, beneficiaryId: "" } : { [f]: e.target.value })}><option value="">—</option>{list.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}</select></td>
  );
  const amountCell = (f: "amount" | "serviceCharge" | "cusDiscount" | "agentCommission" | "agentFee") => (
    <td className="w-num" data-f={f}><input type="number" step="0.01" aria-label={name(f)} aria-invalid={bad(f)} disabled={locked && f !== "amount" && f !== "serviceCharge"} value={r[f]} onFocus={(e) => e.target.select()} onChange={(e) => set({ [f]: num(e.target.value) })} /></td>
  );
  const missing = Object.entries(r.unknown);
  const tone = result?.state === "error" || missing.length ? "bad" : result?.state === "repeat" || r.repeat ? "again" : "";
  const says = missing.length > 0 || r.repeat || (result && result.problems.length + result.warnings.length > 0);
  return (
    <>
    <tr data-i={i} className={tone}>
      <td className="muted">{i + 1}</td>
      <td style={{ width: 140 }} data-f="date"><input type="date" aria-label={name("date")} aria-invalid={bad("date")} value={r.date} onChange={(e) => set({ date: e.target.value })} /></td>
      {choose("customerId", live(lk.customers, r.customerId))}
      <td className="w-desc" data-f="application"><input type="text" list="bulk-services" aria-label={name("application")} value={r.application} onChange={(e) => set({ application: e.target.value })} /></td>
      <td data-f="applicationNo"><input type="text" aria-label={name("applicationNo")} value={r.applicationNo} onChange={(e) => set({ applicationNo: e.target.value })} /></td>
      {amountCell("amount")}
      {choose("cashBookId", live(lk.cashBooks, r.cashBookId))}
      {choose("agentId", live(lk.agents, r.agentId))}
      {amountCell("serviceCharge")}{amountCell("cusDiscount")}{amountCell("agentCommission")}{amountCell("agentFee")}
      {choose("staffId", live(lk.staff, r.staffId))}
      <td data-f="vat"><input type="checkbox" aria-label={name("vat")} aria-invalid={bad("vat")} checked={r.vat} onChange={(e) => set({ vat: e.target.checked })} /></td>
      {withEmployee && <td data-f="beneficiaryId"><EmployeeSelect label={name("beneficiaryId")} employees={employees} lk={lk} customerId={r.customerId} value={r.beneficiaryId} onChange={(beneficiaryId) => set({ beneficiaryId })} /></td>}
      {auto && <td><BulkRule r={r} fill={set} /></td>}
      <td>{result?.state === "ok" && <Badge text={t("bulk.ok")} tone="green" />}</td>
      <td><button type="button" className="lnk red" aria-label={t("bulk.remove", { n: i + 1 })} onClick={() => remove(r.key)}>✕</button></td>
    </tr>
    {says && <tr className={"why " + tone}><td /><td colSpan={16} className="small" data-why={i}><div>
      {missing.length > 0 && !result && <span className="neg">{t("bulk.unknown", { what: missing.map(([f, s]) => `${label(f as Field)} “${s}”`).join(", ") })} </span>}
      {result && result.problems.length > 0 && <span className={result.state === "error" ? "neg" : ""}>{result.problems.join(" ")} </span>}
      {result && result.warnings.length > 0 && <span className="muted">{result.warnings.join(" ")} </span>}
      {(result?.state === "repeat" || r.repeat) && <label className="check"><input type="checkbox" checked={r.repeat} onChange={(e) => set({ repeat: e.target.checked })} /> {t("bulk.another")}</label>}
    </div></td></tr>}
    </>
  );
});

export function EmployeeSelect({ label: text, employees, lk, customerId, value, onChange }: { label: string; employees: Employee[]; lk: Lookups; customerId: string; value: string; onChange: (id: string) => void }) {
  const company = new Map(lk.companies.filter((c) => c.customerId === null || c.customerId === customerId).map((c) => [c.id, c.name]));
  const list = employees.filter((e) => e.id === value || (!e.archivedAt && customerId && company.has(e.companyId)));
  return <select aria-label={text} value={value} onChange={(e) => onChange(e.target.value)}><option value="">—</option>{list.map((e) => <option key={e.id} value={e.id}>{e.name} · {company.get(e.companyId) ?? ""}</option>)}</select>;
}

// ---------------- saved batches ----------------
interface Batch { id: string; no: string; name: string; source: string; createdAt: string; received: number; saved: number; savedByName: string; archivedAt: string | null; archiveReason: string; size: number }
interface BatchDetail extends Batch { rows: { row: number; state: string; txnNo: string; problem: string; date: string; customer: string; service: string; applicationNo: string; amount: number; serviceCharge: number }[]; entries: { counted: number; rejected: number; deleted: number } }

function Batches() {
  const { can } = useAuth();
  const { query } = useRoute();
  const archived = query.get("archived") === "1", open = query.get("batch");
  const { data, error, reload } = useApi<Batch[]>(`/bulk-entry/batches${archived ? "?archived=true" : ""}`);
  const file = (b: Batch, what: string) => download(`/bulk-entry/batches/${b.id}/file?what=${what}`).catch(toastErr);
  const archive = async (b: Batch) => {
    const reason = b.archivedAt ? "" : await ask({ title: t("bulk.archiveTitle", { no: b.no }), text: t("bulk.archiveText"), reason: t("set.reason"), ok: t("bulk.archive") });
    if (reason !== null && (await act(() => api.post(`/bulk-entry/batches/${b.id}/archive`, { archive: !b.archivedAt, reason }), t(b.archivedAt ? "bulk.restored" : "bulk.archived")))) void reload();
  };
  return (
    <Card title={t("bulk.tabSaved")} actions={<label className="check"><input type="checkbox" checked={archived} onChange={(e) => setQuery({ archived: e.target.checked ? "1" : null, batch: null })} /> {t("bulk.showArchived")}</label>}>
      <p className="muted small">{t("bulk.savedHelp")}</p>
      {error && <ErrorBox error={error} />}
      {open && <BatchView id={open} />}
      <Table rows={data} rowKey={(b) => b.id} empty={t("bulk.noBatches")} cols={[
        { h: t("bulk.no"), c: (b) => <button className="lnk" onClick={() => setQuery({ batch: b.id === open ? null : b.id })}>{b.no}</button> },
        { h: t("bulk.when"), c: (b) => fmtDT(b.createdAt) }, { h: t("bulk.by"), c: (b) => b.savedByName }, { h: t("bulk.file"), c: (b) => b.name || <span className="muted">{t("bulk.typedRows")}</span> },
        { h: t("bulk.sent"), r: true, c: (b) => b.received }, { h: t("bulk.savedRows"), r: true, c: (b) => b.saved }, { h: t("bulk.refused"), r: true, c: (b) => b.received - b.saved || "" },
        { h: t("bulk.size"), r: true, c: (b) => (b.size ? `${Math.max(1, Math.round(b.size / 1024))} KB` : "") }, ...(archived ? [{ h: t("set.reason"), c: (b: Batch) => b.archiveReason }] : []),
        { h: "", c: (b) => <span className="row">
          {b.size > 0 && <button className="lnk" onClick={() => file(b, "original")}>{t("bulk.original")}</button>}<button className="lnk" onClick={() => file(b, "result")}>{t("bulk.resultFile")}</button>
          <a href={`#/data-pool?period=all&batch=${b.id}`}>{t("bulk.entries")}</a>{can(...MANAGERS) && <button className="lnk" onClick={() => archive(b)}>{t(b.archivedAt ? "bulk.restore" : "bulk.archive")}</button>}
        </span> },
      ]} />
    </Card>
  );
}

function BatchView({ id }: { id: string }) {
  const { data: b, error } = useApi<BatchDetail>(`/bulk-entry/batches/${id}`);
  if (error) return <ErrorBox error={error} />;
  if (!b) return <Loading />;
  return (
    <Card title={`${b.no} ${b.name}`} actions={<button className="btn2 sm" onClick={() => setQuery({ batch: null })}>{t("search.close")}</button>}>
      <p>{t("bulk.now", { counted: b.entries.counted, rejected: b.entries.rejected, deleted: b.entries.deleted })}</p>
      <Table rows={b.rows} rowKey={(r) => String(r.row)} cols={[
        { h: "#", c: (r) => r.row }, { h: t("bulk.result"), c: (r) => r.state === "saved" ? <Badge text={r.txnNo} tone="green" /> : <span className="neg small">{r.problem}</span> },
        { h: label("date"), c: (r) => r.date }, { h: label("customerId"), c: (r) => r.customer }, { h: label("application"), c: (r) => r.service }, { h: label("applicationNo"), c: (r) => r.applicationNo },
        { h: label("amount"), r: true, c: (r) => money(r.amount) }, { h: label("serviceCharge"), r: true, c: (r) => money(r.serviceCharge) },
      ]} />
    </Card>
  );
}
