/* Price and commission rules: draft, approve, stop. An approved rule is never edited; a later one replaces it. */
import { useEffect, useState, type FormEvent } from "react";
import { api, qs } from "../api";
import { t } from "../i18n";
import type { Key } from "../locales/en";
import { act, fmtDate, invalidateLookups, live, money, nameIn, serviceNames, setQuery, todayStr, useApi, useAuth, useLookups, useRoute, type Lookups } from "../lib";
import { APPROVERS, MANAGERS } from "../nav";
import { Badge, Card, ConfirmButton, ErrorBox, Loading, Page, Table, Tabs, type Col } from "../ui";

type Kind = "agent" | "customer" | "amount";
interface Rule {
  id: string; kind: Kind; serviceItemId: string; agentId: string | null; customerId: string | null; groupId: string | null; commission: number | null; agentFee: number | null;
  serviceCharge: number | null; discount: number | null; fromAmount: number | null; targetServiceId: string | null; effectiveFrom: string; status: "draft" | "approved" | "stopped"; note: string;
}
export interface RuleAnswer { serviceId: string | null; service: string; category: string; serviceCharge: number | null; discount: number | null; commission: number | null; agentFee: number | null; notes: string[]; problem: string | null }
export interface RuleQuery { service: string; amount: number; date: string; agentId?: string | null; customerId?: string | null }
export const askRules = (q: RuleQuery) => api.get<{ on: boolean; answer: RuleAnswer | null }>(`/service-rules/resolve${qs({ ...q })}`).then((r) => r.answer);

/** What the rules say for the job on the screen, a moment after typing stops. Null while rules are off or the service is empty. */
export function useRuleAnswer(on: boolean, q: RuleQuery) {
  const key = on && q.service.trim() ? JSON.stringify(q) : "";
  const [a, setA] = useState<{ key: string; answer: RuleAnswer } | null>(null);
  useEffect(() => {
    if (!key) return;
    let old = false;
    const wait = setTimeout(() => { askRules(JSON.parse(key) as RuleQuery).then((answer) => { if (!old && answer) setA({ key, answer }); }).catch(() => {}); }, 300);
    return () => { old = true; clearTimeout(wait); };
  }, [key]);
  return a && a.key === key ? a.answer : null;
}

/** Under the amounts of an entry: what the rules say, and the reason a manager must give for other values. */
export function RuleNote({ answer, differs, reason, setReason }: { answer: RuleAnswer | null; differs: boolean; reason: string; setReason: (s: string) => void }) {
  const { can } = useAuth();
  if (!answer) return null;
  return (
    <div className="wide" role="status">
      {answer.problem ? <div className="err-box">{answer.problem}</div> : <div className="small muted">{t("rule.used", { service: answer.service })} {answer.notes.join(" ")}</div>}
      {(differs || answer.problem) && (can(...MANAGERS)
        ? <label>{t("rule.overrideReason")}<input required minLength={10} value={reason} onChange={(e) => setReason(e.target.value)} /></label>
        : <div className="small neg">{t("rule.askManager")}</div>)}
    </div>
  );
}

const opt = (n: number | null) => (n === null ? <span className="muted">{t("rule.notSet")}</span> : money(n));
const tone = { draft: "amber", approved: "green", stopped: "grey" } as const;

export function RulesPage() {
  const lk = useLookups();
  const { can } = useAuth();
  const { query } = useRoute();
  const tab = query.get("tab") ?? "agent";
  const { data, error, reload } = useApi<Rule[]>("/service-rules");
  const [stopped, setStopped] = useState(false);
  // "switch" or the rule that is being approved while the rules are on: both need to say who confirmed it
  const [confirming, setConfirming] = useState<"switch" | Rule | null>(null);
  if (!lk) return <Page title={t("rule.title")}><Loading /></Page>;
  const kind = tab as Kind;
  const rows = data?.filter((r) => r.kind === kind && (stopped || r.status !== "stopped"));
  const who = (r: Rule) => r.agentId ? nameIn(lk.agents, r.agentId) : r.customerId ? nameIn(lk.customers, r.customerId) : r.groupId ? t("rule.group", { name: nameIn(lk.customerGroups, r.groupId) }) : t(r.kind === "agent" ? "rule.everyAgent" : "rule.everyCustomer");
  const cols: Col<Rule>[] = [
    { h: t("rule.service"), c: (r) => <b>{nameIn(lk.services, r.serviceItemId)}</b> },
    ...(kind === "amount" ? [{ h: t("rule.from"), r: true, c: (r: Rule) => money(r.fromAmount) }, { h: t("rule.countsAs"), c: (r: Rule) => nameIn(lk.services, r.targetServiceId) }]
      : [{ h: t(kind === "agent" ? "rule.agent" : "rule.customer"), c: who }]),
    ...(kind === "agent" ? [{ h: t("rule.commission"), r: true, c: (r: Rule) => opt(r.commission) }, { h: t("rule.fee"), r: true, c: (r: Rule) => opt(r.agentFee) }] : []),
    ...(kind === "customer" ? [{ h: t("rule.charge"), r: true, c: (r: Rule) => opt(r.serviceCharge) }, { h: t("rule.discount"), r: true, c: (r: Rule) => opt(r.discount) }] : []),
    { h: t("rule.start"), c: (r) => fmtDate(r.effectiveFrom) }, { h: t("rule.status"), c: (r) => <Badge text={t(`rule.${r.status}`)} tone={tone[r.status]} /> },
    { h: "", c: (r) => (
      <span className="row">
        {r.status === "draft" && can(...APPROVERS) && <button className="btn2 sm" onClick={() => lk.settings.autoRules ? setConfirming(r) : act(() => api.post(`/service-rules/${r.id}/approve`), t("rule.approvedOk")).then(reload)}>{t("rule.approve")}</button>}
        {r.status === "draft" && <ConfirmButton label={t("rule.delete")} confirm={t("rule.deleteAsk")} onClick={() => act(() => api.del(`/service-rules/${r.id}`), t("rule.deleted")).then(reload)} />}
        {r.status === "approved" && can(...APPROVERS) && <ConfirmButton label={t("rule.stop")} confirm={t("rule.stopAsk")} onClick={() => act(() => api.post(`/service-rules/${r.id}/stop`), t("rule.stoppedOk")).then(reload)} />}
      </span>
    ) },
  ];
  return (
    <Page title={t("rule.title")} actions={<a className="btn2" href="#/lists/services">{t("rule.services")}</a>}>
      <div className="note">{t(lk.settings.autoRules ? "rule.on" : "rule.off")} {can(...APPROVERS) && (lk.settings.autoRules
        ? <ConfirmButton label={t("rule.switchOff")} confirm={t("rule.switchOffAsk")} onClick={() => act(() => api.post("/service-rules/switch", { on: false }), t("rule.isOff")).then(() => invalidateLookups())} />
        : <button className="btn2 sm" onClick={() => setConfirming("switch")}>{t("rule.switchOn")}</button>)}</div>
      {confirming && <Confirmation rule={confirming === "switch" ? null : nameIn(lk.services, confirming.serviceItemId)} close={() => setConfirming(null)}
        save={(c) => confirming === "switch" ? act(() => api.post("/service-rules/switch", { on: true, ...c }), t("rule.isOn")).then((x) => { if (x) { setConfirming(null); invalidateLookups(); } })
          : act(() => api.post(`/service-rules/${confirming.id}/approve`, c), t("rule.approvedOk")).then((x) => { if (x) { setConfirming(null); void reload(); } })} />}
      <Tabs value={tab} onChange={(v) => setQuery({ tab: v })} tabs={(["agent", "customer", "amount", "try", "names"] as const).map((k) => [k, t(`rule.tab.${k}`)])} />
      {error && <ErrorBox error={error} />}
      {tab === "try" ? <TryIt lk={lk} /> : tab === "names" ? <Names /> : (
        <Card>
          <p className="muted small">{t(`rule.help.${kind}` as Key)}</p>
          <RuleForm key={kind} kind={kind} lk={lk} done={reload} />
          <Table rows={rows} rowKey={(r) => r.id} empty={t("rule.none")} cols={cols} />
          <label className="check"><input type="checkbox" checked={stopped} onChange={(e) => setStopped(e.target.checked)} /> {t("rule.showStopped")}</label>
        </Card>
      )}
    </Page>
  );
}

/** Who confirmed the rules for real use. The app writes it down with the exact list of rules. */
function Confirmation({ rule, close, save }: { rule: string | null; close: () => void; save: (c: { confirmedBy: string; confirmedOn: string; reference: string }) => void }) {
  const [v, setV] = useState({ confirmedBy: "", confirmedOn: todayStr(), reference: "" });
  return (
    <Card title={rule ? t("rule.confirmOne", { name: rule }) : t("rule.confirmTitle")}>
      <p className="muted small">{t("rule.confirmHelp")}</p>
      <form className="form g4" onSubmit={(e) => { e.preventDefault(); save(v); }}>
        <label>{t("rule.confirmedBy")}<input required minLength={3} maxLength={100} value={v.confirmedBy} onChange={(e) => setV({ ...v, confirmedBy: e.target.value })} /></label>
        <label>{t("rule.confirmedOn")}<input type="date" required max={todayStr()} value={v.confirmedOn} onChange={(e) => setV({ ...v, confirmedOn: e.target.value })} /></label>
        <label>{t("rule.reference")}<input required minLength={5} maxLength={200} value={v.reference} onChange={(e) => setV({ ...v, reference: e.target.value })} /></label>
        <div className="row"><button className="btn">{t(rule ? "rule.approve" : "rule.switchOn")}</button><button type="button" className="btn2" onClick={close}>{t("ui.cancel")}</button></div>
      </form>
    </Card>
  );
}

function RuleForm({ kind, lk, done }: { kind: Kind; lk: Lookups; done: () => void }) {
  const start = { serviceItemId: "", agentId: "", customerId: "", groupId: "", commission: "", agentFee: "", serviceCharge: "", discount: "", fromAmount: "", targetServiceId: "", effectiveFrom: todayStr() };
  const [v, setV] = useState(start);
  const set = (p: Partial<typeof start>) => setV({ ...v, ...p });
  const nul = (s: string) => (s === "" ? null : Number(s));
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const body = { kind, serviceItemId: v.serviceItemId, agentId: v.agentId || null, customerId: v.customerId || null, groupId: v.groupId || null, commission: nul(v.commission), agentFee: nul(v.agentFee), serviceCharge: nul(v.serviceCharge), discount: nul(v.discount), fromAmount: nul(v.fromAmount), targetServiceId: v.targetServiceId || null, effectiveFrom: v.effectiveFrom };
    if (await act(() => api.post("/service-rules", body), t("rule.added"))) { setV({ ...start, serviceItemId: v.serviceItemId, effectiveFrom: v.effectiveFrom }); done(); }
  };
  const pick = (k: "serviceItemId" | "targetServiceId" | "agentId" | "customerId" | "groupId", label: Key, list: { id: string; name: string }[], blankText: string, req = false, off = false) => (
    <label>{t(label)}<select required={req} disabled={off} value={v[k]} onChange={(e) => set({ [k]: e.target.value })}><option value="">{blankText}</option>{list.map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
  );
  const amt = (k: "commission" | "agentFee" | "serviceCharge" | "discount" | "fromAmount", label: Key, req = false) => (
    <label>{t(label)}<input type="number" min="0" step="0.01" required={req} placeholder={req ? "" : t("rule.notSet")} value={v[k]} onChange={(e) => set({ [k]: e.target.value })} /></label>
  );
  if (!lk.services.some((s) => !s.archived)) return <p>{t("rule.noServices")} <a href="#/lists/services?new=1">{t("rule.addService")}</a></p>;
  return (
    <form className="form g4" onSubmit={submit} style={{ marginBottom: 14 }}>
      {pick("serviceItemId", "rule.service", live(lk.services), t("ui.choose"), true)}
      {kind === "agent" && <>{pick("agentId", "rule.agent", live(lk.agents), t("rule.everyAgent"))}{amt("commission", "rule.commission")}{amt("agentFee", "rule.fee")}</>}
      {kind === "customer" && <>{pick("customerId", "rule.customer", live(lk.customers), t("rule.everyCustomer"), false, !!v.groupId)}{pick("groupId", "rule.orGroup", lk.customerGroups, "—", false, !!v.customerId)}{amt("serviceCharge", "rule.charge")}{amt("discount", "rule.discount")}</>}
      {kind === "amount" && <>{amt("fromAmount", "rule.from", true)}{pick("targetServiceId", "rule.countsAs", live(lk.services), t("ui.choose"), true)}</>}
      <label>{t("rule.start")}<input type="date" required value={v.effectiveFrom} onChange={(e) => set({ effectiveFrom: e.target.value })} /></label>
      <div><button className="btn">{t("rule.addDraft")}</button></div>
    </form>
  );
}

function TryIt({ lk }: { lk: Lookups }) {
  const [v, setV] = useState({ service: "", amount: "", agentId: "", customerId: "", date: todayStr() });
  const a = useRuleAnswer(true, { service: v.service, amount: Number(v.amount) || 0, date: v.date, agentId: v.agentId || null, customerId: v.customerId || null });
  return (
    <Card>
      <p className="muted small">{t("rule.tryHelp")}</p>
      <div className="form g4">
        <label>{t("rule.service")}<input list="try-services" value={v.service} onChange={(e) => setV({ ...v, service: e.target.value })} /></label>
        <datalist id="try-services">{serviceNames(lk).map((s) => <option key={s} value={s} />)}</datalist>
        <label>{t("rule.govFee")}<input type="number" step="0.01" value={v.amount} onChange={(e) => setV({ ...v, amount: e.target.value })} /></label>
        <label>{t("rule.agent")}<select value={v.agentId} onChange={(e) => setV({ ...v, agentId: e.target.value })}><option value="">—</option>{live(lk.agents).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
        <label>{t("rule.customer")}<select value={v.customerId} onChange={(e) => setV({ ...v, customerId: e.target.value })}><option value="">—</option>{live(lk.customers).map((x) => <option key={x.id} value={x.id}>{x.name}</option>)}</select></label>
        <label>{t("rule.date")}<input type="date" value={v.date} onChange={(e) => setV({ ...v, date: e.target.value })} /></label>
      </div>
      {a && <div role="status" style={{ marginTop: 12 }}>
        {a.problem ? <div className="err-box">{a.problem}</div> : <Table rows={[a]} cols={[{ h: t("rule.countsAs"), c: (x) => <b>{x.service}</b> }, { h: t("rule.charge"), r: true, c: (x) => opt(x.serviceCharge) }, { h: t("rule.discount"), r: true, c: (x) => opt(x.discount) }, { h: t("rule.commission"), r: true, c: (x) => opt(x.commission) }, { h: t("rule.fee"), r: true, c: (x) => opt(x.agentFee) }]} />}
        {a.notes.map((n) => <p key={n} className="muted small">{n}</p>)}
      </div>}
    </Card>
  );
}

/** Names typed in entries that are not in the service list yet, and the same name written in different ways. */
function Names() {
  const { data, error, reload } = useApi<{ spellings: string[]; entries: number }[]>("/service-rules/names");
  return (
    <Card>
      <p className="muted small">{t("rule.namesHelp")}</p>
      {error && <ErrorBox error={error} />}
      <Table rows={data} rowKey={(r) => r.spellings[0]} empty={t("rule.namesNone")} cols={[
        { h: t("rule.name"), c: (r) => <b>{r.spellings[0]}</b> }, { h: t("rule.alsoWritten"), c: (r) => r.spellings.slice(1).join(", ") }, { h: t("rule.entries"), r: true, c: (r) => r.entries },
        { h: "", c: (r) => <button className="btn2 sm" onClick={() => act(() => api.post("/services", { name: r.spellings[0], aliases: r.spellings.slice(1) }), t("rule.nameAdded")).then(() => { void reload(); invalidateLookups(); })}>{t("rule.addToList")}</button> },
      ]} />
    </Card>
  );
}
