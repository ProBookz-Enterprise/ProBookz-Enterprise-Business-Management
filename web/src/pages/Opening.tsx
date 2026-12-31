/* Opening balances: one date, one table per kind of account, preview, then save everything together. */
import { useEffect, useState, type ClipboardEvent } from "react";
import { api } from "../api";
import { t } from "../i18n";
import type { Key } from "../locales/en";
import { act, fmtDT, fmtDate, invalidateLookups, money, toastErr, toastOk, todayStr, useApi, useAuth } from "../lib";
import { Badge, Card, ErrorBox, Loading, Money, Page, Table, Tabs } from "../ui";

type Type = "customer" | "agent" | "cash" | "card" | "loan" | "partner" | "staff" | "company";
type Cell = "name" | "phone" | "owesUs" | "weOwe" | "balance" | "limit" | "customer";
type Draft = Record<Cell, string>;
interface Values { owesUs: number; weOwe: number; balance: number; limit: number }
interface PreviewRow { row: number; type: Type; name: string; state: "new" | "set" | "same" | "error"; problems: string[]; before: Values; after: Values }
interface Preview { date: string; hash: string | null; rows: PreviewRow[]; problems: string[]; warnings: string[]; totals: Record<string, { accounts: number; owesUs: number; weOwe: number; balance: number }> }
interface Account { type: Type; id: string; name: string; values: Values; isSet: boolean; archived: boolean }
interface Batch { id: string; createdAt: string; kind: string; openingDate: string; accounts: number; owesUs: number; weOwe: number; cash: number; capital: number; reason: string; savedByName: string; rows: { type: Type; accountId: string; name: string; added: boolean; oldOwesUs: number; oldWeOwe: number; oldBalance: number; owesUs: number; weOwe: number; balance: number; limit: number | null }[] }
interface Overview { date: string | null; types: Record<string, string>; accounts: Account[]; batches: Batch[] }

const TYPES: Type[] = ["customer", "agent", "cash", "card", "loan", "partner", "staff", "company"];
const CELLS: Record<Type, Cell[]> = {
  customer: ["name", "phone", "owesUs", "weOwe"], agent: ["name", "phone", "weOwe", "owesUs"], cash: ["name", "balance"], card: ["name", "weOwe", "limit"],
  loan: ["name", "weOwe"], partner: ["name", "phone", "balance"], staff: ["name", "phone", "balance", "owesUs"], company: ["name", "customer"],
};
const AMOUNTS: Cell[] = ["owesUs", "weOwe", "balance", "limit"];
const FILE: [string, Cell | "type"][] = [["type", "type"], ["name", "name"], ["phone", "phone"], ["owes_us", "owesUs"], ["we_owe", "weOwe"], ["balance", "balance"], ["limit", "limit"], ["customer", "customer"]];
/** The heading depends on the account: "We owe" is an advance for a customer and the debt of a card. */
const heading = (type: Type, c: Cell) => { const k = `open.${type}.${c}`; return t((k in HEADINGS ? k : `open.${c}`) as Key); };
const HEADINGS = { "open.customer.weOwe": 1, "open.card.weOwe": 1, "open.loan.weOwe": 1, "open.staff.balance": 1, "open.staff.owesUs": 1, "open.partner.balance": 1 };

const blank = (): Draft => ({ name: "", phone: "", owesUs: "", weOwe: "", balance: "", limit: "", customer: "" });
const blanks = (n: number) => Array.from({ length: n }, blank);
const empty = (r: Draft) => Object.values(r).every((v) => !v.trim());
/** "1,250.50" → 1250.5; null when empty; NaN when it is not an amount, so a typing mistake is never read as another amount. */
const amount = (s: string) => { const x = s.trim(); return x === "" ? null : /^-?(\d+|\d{1,3}(,\d{3})+)(\.\d+)?$/.test(x) ? Number(x.replace(/,/g, "")) : NaN; };

/** Rows of a pasted table or a CSV file; understands quotes, tabs, commas and semicolons. */
export function parseTable(text: string, sep?: string): string[][] {
  const s = text.replace(/^\uFEFF/, "");
  const first = s.split(/\r?\n/, 1)[0];
  const by = sep ?? ["\t", ";", ","].find((x) => first.includes(x)) ?? ",";
  const rows: string[][] = [[""]];
  let quoted = false;
  for (let i = 0; i < s.length; i++) {
    const c = s[i], row = rows[rows.length - 1];
    if (quoted) { if (c === '"' && s[i + 1] === '"') { row[row.length - 1] += '"'; i++; } else if (c === '"') quoted = false; else row[row.length - 1] += c; }
    else if (c === '"' && row[row.length - 1] === "") quoted = true;
    else if (c === by) row.push("");
    else if (c === "\n") rows.push([""]);
    else if (c !== "\r") row[row.length - 1] += c;
  }
  return rows.map((r) => r.map((x) => x.trim())).filter((r) => r.some((x) => x !== ""));
}

type Drafts = Record<Type, Draft[]>;
const fresh = (): Drafts => Object.fromEntries(TYPES.map((k) => [k, blanks(5)])) as Drafts;
/** Typed rows stay while the person looks at another page; they belong to one business. */
let kept: { tenant: string; rows: Drafts; date: string } | null = null;

export function OpeningPage() {
  const { biz } = useAuth();
  const { data, error, reload } = useApi<Overview>("/opening");
  const tenant = biz?.tenantId ?? "";
  const [rows, setRows] = useState<Drafts>(() => (kept?.tenant === tenant ? kept.rows : fresh()));
  const [date, setDate] = useState(() => (kept?.tenant === tenant ? kept.date : ""));
  const [tab, setTab] = useState<string>("customer");
  const [preview, setPreview] = useState<Preview | null>(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => { kept = { tenant, rows, date }; }, [tenant, rows, date]);
  if (error) return <Page title={t("open.title")}><ErrorBox error={error} /></Page>;
  if (!data) return <Page title={t("open.title")}><Loading /></Page>;

  const types = TYPES.filter((k) => k in data.types);
  const type = tab as Type;
  const day = data.date ?? date;
  // every edit makes the preview old: it must be made again before saving
  const change = (k: Type, list: Draft[]) => { setRows((r) => ({ ...r, [k]: list })); setPreview(null); };
  const lines = types.flatMap((k) => rows[k].map((r, i) => ({ k, i, r }))).filter((x) => !empty(x.r));
  const bad = lines.filter((x) => CELLS[x.k].some((c) => AMOUNTS.includes(c) && Number.isNaN(amount(x.r[c]) ?? 0)));
  const body = () => ({ date: day || null, rows: lines.map(({ k, r }) => ({ type: k, name: r.name, phone: r.phone, customer: r.customer, ...Object.fromEntries(CELLS[k].filter((c) => AMOUNTS.includes(c)).map((c) => [c, amount(r[c])])) })) });
  const found = (k: Type, i: number) => { const n = lines.findIndex((x) => x.k === k && x.i === i); return n < 0 ? undefined : preview?.rows.find((p) => p.row === n + 1); };

  const doPreview = async () => {
    if (bad.length) { setTab(bad[0].k); toastErr(new Error(t("open.badAmount", { name: bad[0].r.name || String(bad[0].i + 1) }))); return; }
    setBusy(true);
    try {
      const p = await api.post<Preview>("/opening/preview", body());
      setPreview(p);
      const first = p.rows.find((r) => r.state === "error");
      if (first && types.includes(first.type)) setTab(first.type);
    } catch (e) { toastErr(e); } finally { setBusy(false); }
  };
  const save = async () => {
    if (!preview?.hash) return;
    setBusy(true);
    try {
      const r = await api.post<{ already: boolean; batch: Batch }>("/opening/save", { ...body(), hash: preview.hash });
      toastOk(r.already ? t("open.already") : t("open.saved", { n: r.batch.accounts }));
      setRows(fresh()); setPreview(null); invalidateLookups(); void reload();
    } catch (e) { toastErr(e); } finally { setBusy(false); }
  };

  const template = () => {
    const example: Record<Type, string> = { customer: "customer,Example customer,0500000000,1000,,,,", agent: "agent,Example agent,,50,500,,,", cash: "cash,Cash,,,,200,,", card: "card,Example card,,,300,,5000,", loan: "loan,Example loan,,,7000,,,", partner: "partner,Example partner,,,,900,,", staff: "staff,Example person,,30,,20,,", company: "company,Example company,,,,,,Example customer" };
    const url = URL.createObjectURL(new Blob(["\uFEFF" + [FILE.map((f) => f[0]).join(","), ...types.map((k) => example[k])].join("\r\n")], { type: "text/csv" }));
    Object.assign(document.createElement("a"), { href: url, download: "opening-balances-template.csv" }).click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  const importFile = async (f: File) => {
    const [head, ...list] = parseTable(await f.text());
    const at = FILE.map(([h]) => head?.findIndex((x) => x.toLowerCase().replace(/[ -]/g, "_") === h) ?? -1);
    if (at[0] < 0 || at[1] < 0) { toastErr(new Error(t("open.badFile"))); return; }
    const next = Object.fromEntries(TYPES.map((k) => [k, rows[k].filter((r) => !empty(r))])) as Drafts;
    const unknown: string[] = [];
    for (const r of list) {
      const k = (r[at[0]] ?? "").toLowerCase() as Type;
      if (!types.includes(k)) { unknown.push(r[at[0]] || "?"); continue; }
      const d = blank();
      FILE.forEach(([, c], i) => { if (c !== "type" && at[i] >= 0) d[c] = r[at[i]] ?? ""; });
      next[k].push(d);
    }
    if (unknown.length) { toastErr(new Error(t("open.unknownType", { type: unknown[0], n: unknown.length }))); return; } // all or nothing, like saving
    for (const k of TYPES) if (!next[k].length) next[k] = blanks(5);
    setRows(next); setPreview(null);
    const start = TYPES.find((k) => list.some((r) => (r[at[0]] ?? "").toLowerCase() === k)); if (start) setTab(start);
    toastOk(t("open.imported", { n: list.length }));
  };

  return (
    <Page title={t("open.title")} actions={<>
      <button className="btn2" onClick={template}>{t("open.template")}</button>
      <label className="btn2 file">{t("open.import")}<input type="file" accept=".csv,.txt,text/csv" onChange={(e) => { const f = e.target.files?.[0]; if (f) void importFile(f).catch(toastErr); e.target.value = ""; }} /></label>
    </>}>
      <Card>
        <div className="row">
          <label>{t("open.date")}<input type="date" max={todayStr()} disabled={!!data.date} value={day} onChange={(e) => { setDate(e.target.value); setPreview(null); }} /></label>
          {data.date && <ChangeDate date={data.date} done={reload} />}
        </div>
        <p className="muted small">{t("open.help")}</p>
        <Tabs value={tab} onChange={setTab} tabs={types.map((k) => { const n = rows[k].filter((r) => !empty(r)).length, e = preview?.rows.filter((r) => r.type === k && r.state === "error").length; return [k, `${t(`open.type.${k}` as Key)}${n ? ` (${n})` : ""}${e ? " ⚠" : ""}`]; })} />
        <Grid key={type} type={type} rows={rows[type]} setRows={(l) => change(type, l)} found={(i) => found(type, i)} />
        <div className="row" style={{ marginTop: 12 }}>
          <button className="btn2" disabled={busy || !lines.length} onClick={doPreview}>{t("open.preview")}</button>
          <button className="btn" disabled={busy || !preview?.hash} onClick={save}>{t("open.save")}</button>
          {!preview && lines.length > 0 && <span className="muted small">{t("open.needPreview")}</span>}
        </div>
        {preview && <Result p={preview} />}
      </Card>
      <Present accounts={data.accounts} done={() => { void reload(); }} />
      <Log batches={data.batches} />
    </Page>
  );
}

function Grid({ type, rows, setRows, found }: { type: Type; rows: Draft[]; setRows: (r: Draft[]) => void; found: (i: number) => PreviewRow | undefined }) {
  const cells = CELLS[type];
  const set = (i: number, c: Cell, v: string) => setRows(rows.map((r, j) => (j === i ? { ...r, [c]: v } : r)));
  // paste a block copied from Excel: it fills the cells to the right and below
  const paste = (e: ClipboardEvent, i: number, c: Cell) => {
    const text = e.clipboardData.getData("text/plain");
    if (!/[\t\n]/.test(text.trim())) return;
    e.preventDefault();
    const block = parseTable(text, "\t"), start = cells.indexOf(c);
    const next = [...rows, ...blanks(Math.max(0, i + block.length - rows.length))].map((r) => ({ ...r }));
    block.forEach((line, y) => line.forEach((v, x) => { const k = cells[start + x]; if (k) next[i + y][k] = v; }));
    setRows(next);
  };
  return (
    <>
      <div className="table-wrap">
        <table className="lines">
          <thead><tr><th>#</th>{cells.map((c) => <th key={c}>{heading(type, c)}</th>)}<th></th><th></th></tr></thead>
          <tbody>{rows.map((r, i) => {
            const p = found(i);
            return (
              <tr key={i}>
                <td className="muted">{i + 1}</td>
                {cells.map((c) => <td key={c} className={AMOUNTS.includes(c) ? "w-num" : "w-desc"}><input aria-label={`${heading(type, c)} ${i + 1}`} inputMode={AMOUNTS.includes(c) ? "decimal" : undefined} style={AMOUNTS.includes(c) ? { textAlign: "right" } : undefined}
                  aria-invalid={(AMOUNTS.includes(c) && Number.isNaN(amount(r[c]) ?? 0)) || undefined} value={r[c]} onChange={(e) => set(i, c, e.target.value)} onPaste={(e) => paste(e, i, c)} /></td>)}
                <td>{p && (p.state === "error" ? <span className="neg small">{p.problems.join(" ")}</span> : <Badge text={t(`open.state.${p.state}` as Key)} tone={p.state === "same" ? "grey" : "green"} />)}</td>
                <td><button type="button" className="lnk red" aria-label={t("open.remove", { n: i + 1 })} onClick={() => setRows(rows.filter((_, j) => j !== i))}>✕</button></td>
              </tr>
            );
          })}</tbody>
        </table>
      </div>
      <div className="row">
        <button type="button" className="btn2 sm" onClick={() => setRows([...rows, blank()])}>{t("open.add1")}</button>
        <button type="button" className="btn2 sm" onClick={() => setRows([...rows, ...blanks(10)])}>{t("open.add10")}</button>
        <button type="button" className="lnk red" onClick={() => setRows(blanks(5))}>{t("open.clear")}</button>
        <span className="muted small">{t("open.pasteHint")}</span>
      </div>
    </>
  );
}

function Result({ p }: { p: Preview }) {
  const wrong = p.rows.filter((r) => r.state === "error").length;
  return (
    <div style={{ marginTop: 12 }} role="status">
      {p.problems.map((x) => <div key={x} className="err-box">{x}</div>)}
      {wrong > 0 && <div className="err-box">{t("open.errors", { n: wrong })}</div>}
      {p.warnings.map((x) => <div key={x} className="note">{x}</div>)}
      {p.hash && <>
        <div className="note">{t("open.ready", { date: fmtDate(p.date) })}</div>
        <Table rows={Object.entries(p.totals)} cols={[
          { h: t("open.kind"), c: ([k]) => t(`open.type.${k}` as Key) }, { h: t("open.accounts"), r: true, c: ([, v]) => v.accounts },
          { h: t("open.owesUs"), r: true, c: ([, v]) => <Money v={v.owesUs} /> }, { h: t("open.weOwe"), r: true, c: ([, v]) => <Money v={v.weOwe} /> }, { h: t("open.balance"), r: true, c: ([, v]) => <Money v={v.balance} /> },
        ]} />
      </>}
    </div>
  );
}

function ChangeDate({ date, done }: { date: string; done: () => void }) {
  const [v, setV] = useState<{ date: string; reason: string } | null>(null);
  if (!v) return <button className="lnk" onClick={() => setV({ date, reason: "" })}>{t("open.changeDate")}</button>;
  return (
    <form className="row" onSubmit={async (e) => { e.preventDefault(); if (await act(() => api.post("/opening/date", v), t("open.dateSaved"))) { setV(null); done(); } }}>
      <label>{t("open.newDate")}<input type="date" required max={todayStr()} value={v.date} onChange={(e) => setV({ ...v, date: e.target.value })} /></label>
      <label>{t("open.reason")}<input required minLength={10} value={v.reason} onChange={(e) => setV({ ...v, reason: e.target.value })} /></label>
      <button className="btn sm">{t("ui.save")}</button><button type="button" className="btn2 sm" onClick={() => setV(null)}>{t("ui.cancel")}</button>
    </form>
  );
}

function Present({ accounts, done }: { accounts: Account[]; done: () => void }) {
  const [edit, setEdit] = useState<Account | null>(null);
  const set = accounts.filter((a) => a.isSet);
  const show = (a: Account, c: "owesUs" | "weOwe" | "balance") => CELLS[a.type].includes(c) ? <Money v={a.values[c]} /> : "";
  return (
    <Card title={t("open.present")}>
      {edit && <Correct key={edit.id} a={edit} close={() => setEdit(null)} done={() => { setEdit(null); done(); }} />}
      <Table rows={set} rowKey={(a) => a.id} empty={t("open.none")} cols={[
        { h: t("open.kind"), c: (a) => t(`open.type.${a.type}` as Key) }, { h: t("open.name"), c: (a) => <b>{a.name}</b> },
        { h: t("open.owesUs"), r: true, c: (a) => show(a, "owesUs"), total: (r) => r.reduce((n, a) => n + a.values.owesUs, 0) }, { h: t("open.weOwe"), r: true, c: (a) => show(a, "weOwe"), total: (r) => r.reduce((n, a) => n + a.values.weOwe, 0) },
        { h: t("open.balance"), r: true, c: (a) => show(a, "balance"), total: (r) => r.reduce((n, a) => n + a.values.balance, 0) },
        { h: "", c: (a) => <button className="lnk" onClick={() => setEdit(a)}>{t("open.correct")}</button> },
      ]} />
    </Card>
  );
}

function Correct({ a, close, done }: { a: Account; close: () => void; done: () => void }) {
  const cells = CELLS[a.type].filter((c): c is "owesUs" | "weOwe" | "balance" => c === "owesUs" || c === "weOwe" || c === "balance");
  const [v, setV] = useState<Record<string, string>>(Object.fromEntries(cells.map((c) => [c, String(a.values[c])])));
  const [reason, setReason] = useState("");
  const submit = async () => {
    const values = Object.fromEntries(cells.map((c) => [c, amount(v[c])]));
    if (Object.values(values).some((x) => Number.isNaN(x ?? 0))) { toastErr(new Error(t("open.badAmount", { name: a.name }))); return; }
    if (await act(() => api.post("/opening/correct", { type: a.type, id: a.id, ...values, reason, seen: a.values }), t("open.corrected"))) done();
  };
  return (
    <form className="card row" onSubmit={(e) => { e.preventDefault(); void submit(); }}>
      <b>{a.name}</b>
      {cells.map((c) => <label key={c}>{heading(a.type, c)}<input inputMode="decimal" value={v[c]} onChange={(e) => setV({ ...v, [c]: e.target.value })} /></label>)}
      <label>{t("open.reason")}<input required minLength={10} value={reason} onChange={(e) => setReason(e.target.value)} /></label>
      <button className="btn sm">{t("open.saveCorrection")}</button><button type="button" className="btn2 sm" onClick={close}>{t("ui.cancel")}</button>
      <span className="muted small">{t("open.correctHelp")}</span>
    </form>
  );
}

function Log({ batches }: { batches: Batch[] }) {
  const [open, setOpen] = useState<string | null>(null);
  const b = batches.find((x) => x.id === open);
  return (
    <Card title={t("open.log")}>
      <Table rows={batches} rowKey={(x) => x.id} empty={t("open.noLog")} cols={[
        { h: t("open.when"), c: (x) => fmtDT(x.createdAt) }, { h: t("open.who"), c: (x) => x.savedByName }, { h: t("open.what"), c: (x) => t(`open.kind.${x.kind}` as Key) }, { h: t("open.date"), c: (x) => fmtDate(x.openingDate) },
        { h: t("open.accounts"), r: true, c: (x) => x.accounts }, { h: t("open.owesUs"), r: true, c: (x) => <Money v={x.owesUs} /> }, { h: t("open.weOwe"), r: true, c: (x) => <Money v={x.weOwe} /> },
        { h: t("open.cash"), r: true, c: (x) => <Money v={x.cash} /> }, { h: t("open.capital"), r: true, c: (x) => <Money v={x.capital} /> }, { h: t("set.reason"), c: (x) => x.reason },
        { h: "", c: (x) => x.rows.length > 0 && <button className="lnk" aria-expanded={open === x.id} onClick={() => setOpen(open === x.id ? null : x.id)}>{t(open === x.id ? "open.hide" : "open.show")}</button> },
      ]} />
      {b && <Table rows={b.rows} rowKey={(r) => r.accountId} cols={[
        { h: t("open.kind"), c: (r) => t(`open.type.${r.type}` as Key) }, { h: t("open.name"), c: (r) => <>{r.name} {r.added && <Badge text={t("open.state.new")} />}</> },
        { h: t("open.before"), c: (r) => sides(r.type, { owesUs: r.oldOwesUs, weOwe: r.oldWeOwe, balance: r.oldBalance }) }, { h: t("open.after"), c: (r) => <b>{sides(r.type, r)}</b> },
        { h: t("open.limit"), r: true, c: (r) => r.limit !== null ? <Money v={r.limit} /> : "" },
      ]} />}
    </Card>
  );
}
const sides = (type: Type, v: { owesUs: number; weOwe: number; balance: number }) =>
  (["owesUs", "weOwe", "balance"] as const).filter((c) => CELLS[type].includes(c)).map((c) => `${heading(type, c)}: ${money(v[c])}`).join(" · ");
