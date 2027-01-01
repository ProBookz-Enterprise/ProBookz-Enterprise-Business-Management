import { t } from "../i18n";
import { fmtDate, money, useApi, useAuth } from "../lib";
import { Icon } from "../icons";
import { FINANCE, FOCUS, MENU, OFFICE } from "../nav";
import { Badge, Card, ErrorBox, Loading, Money, Page, Stat, Table } from "../ui";

/** null = the API does not give this figure to this role; the block is then not shown at all. */
interface Dash {
  today: string; todaySales: number | null; todayCount: number | null; todayProfit: number | null; collectedToday: number | null;
  monthProfit: number | null; monthExpenses: number | null; monthNet: number | null; receivable: number | null;
  cash: { id: string; name: string; balance: number }[];
  cards: { cashBook: { id: string; name: string }; owed: number; available: number; usedPercent: number; state: string; due: number; dueDate: string | null; alert: boolean }[];
  pendingWork: number; overdueWork: number; waitingApproval: number;
  last7: { date: string; sales: number; profit: number | null }[];
  alerts: { level: string; text: string; link: string }[];
  reminders: { id: string; date: string; title: string; type: string; amount: number | null }[];
}

export function Dashboard() {
  const { biz, session, allows } = useAuth();
  const { data: d, error, reload } = useApi<Dash>("/dashboard");
  if (error && !d) return <Page title={t("dash.title")}><ErrorBox error={error} /><button className="btn2" onClick={reload}>{t("app.retry")}</button></Page>;
  if (!d) return <Page title={t("dash.title")}><Loading /></Page>;
  const max = Math.max(1, ...d.last7.map((x) => x.sales));
  const office = allows({ roles: OFFICE }), seesMoney = allows({ module: "money", roles: OFFICE }), daily = allows({ module: "daily", roles: OFFICE });
  const tasks = (biz ? FOCUS[biz.role].tasks : []).flatMap((to) => MENU.flatMap((g) => g.items.filter((i) => i.to === to && allows(i)).map((i) => ({ ...i, icon: g.icon }))));
  return (
    <Page title={t("dash.title")} sub={t("dash.overview", { date: fmtDate(d.today) })} actions={office && !session?.readOnly && <>
      {allows({ module: "sales" }) && <a className="btn2" href="#/invoices/new">{t("dash.newInvoice")}</a>}
      {allows({ module: "daily" }) && <a className="btn" href="#/quick">{t("dash.quick")}</a>}
    </>}>
      <div className="grid">
        {d.todaySales !== null && <Stat label={t("dash.sales")} value={money(d.todaySales)} sub={t("dash.entries", { n: d.todayCount ?? 0 })} to={daily ? `/data-pool?from=${d.today}&to=${d.today}` : undefined} />}
        {d.todayProfit !== null && <Stat label={t("dash.profit")} value={money(d.todayProfit)} tone="green" />}
        {d.collectedToday !== null && <Stat label={t("dash.collected")} value={money(d.collectedToday)} to={seesMoney ? "/payments" : undefined} />}
        {d.receivable !== null && <Stat label={t("dash.owe")} value={money(d.receivable)} tone="amber" sub={<a href="#/receivables">{t("nav.receivables")}</a>} />}
        {d.monthNet !== null && <Stat label={t("dash.monthNet")} value={money(d.monthNet)} tone={d.monthNet < 0 ? "red" : "green"} sub={t("dash.monthSub", { profit: money(d.monthProfit), expenses: money(d.monthExpenses) })} to={allows({ module: "reports", roles: FINANCE }) ? "/reports/pl" : undefined} />}
        <Stat label={t("dash.pending")} value={d.pendingWork} sub={d.overdueWork ? <a className="neg" href="#/work?show=overdue">{t("dash.overdue", { n: d.overdueWork })}</a> : <a href="#/work">{t("dash.noneOverdue")}</a>} />
        {d.waitingApproval > 0 && <Stat label={t("dash.waiting")} value={d.waitingApproval} tone="amber" sub={<a href="#/data-pool?status=waiting">{t("dash.review")}</a>} />}
      </div>

      <div className="cols2 lead">
        <Card title={t("dash.alerts")}>
          {d.alerts.length === 0 ? <div className="muted">{t("dash.clear")}</div> : (
            <ul className="alerts">{d.alerts.map((a, i) => {
              const urgent = a.level === "neg" || a.level === "danger", soon = a.level === "warn";
              return <li key={i}><Badge text={t(urgent ? "dash.urgent" : soon ? "dash.soon" : "dash.info")} tone={urgent ? "red" : soon ? "amber" : "blue"} /> {a.link ? <a href={"#" + a.link}>{a.text}</a> : a.text}</li>;
            })}</ul>
          )}
        </Card>
        {tasks.length > 0 && <Card title={t("dash.tasks")} actions={biz && <span className="muted small">{t("dash.tasksFor", { role: t(`role.${biz.role}`) })}</span>}>
          <div className="tasks">{tasks.map((i) => <a key={i.to} href={"#" + i.to}><Icon name={i.icon} />{t(i.label)}</a>)}</div>
        </Card>}
      </div>

      {d.last7.length > 0 && <Card title={t("dash.week")}>
        <div className="bars">
          {d.last7.map((x) => {
            const label = x.profit === null ? t("dash.bar", { date: fmtDate(x.date), sales: money(x.sales) }) : t("dash.barProfit", { date: fmtDate(x.date), sales: money(x.sales), profit: money(x.profit) });
            return (
              <div key={x.date} className="bar-col" title={label} role="img" aria-label={label}>
                <div className="bar-value num">{x.sales ? money(x.sales) : ""}</div>
                <div className="bar" style={{ height: `${(x.sales / max) * 120}px` }} />
                <div className="small muted">{x.date.slice(8)}</div>
              </div>
            );
          })}
        </div>
      </Card>}

      <div className="cols2">
        {d.cash.length > 0 && allows({ module: "money", roles: OFFICE }) && <Card title={t("nav.cashBooks")} actions={<a href="#/cash-books">{t("dash.all")}</a>}>
          <Table rows={d.cash} cols={[{ h: t("dash.account"), c: (r) => <a href={`#/cash-books/${r.id}`}>{r.name}</a> }, { h: t("dash.balance"), r: true, c: (r) => <Money v={r.balance} />, total: (rs) => rs.reduce((a, r) => a + r.balance, 0) }]} />
        </Card>}
        {d.cards.length > 0 && <Card title={t("nav.cards")} actions={<a href="#/cards">{t("dash.all")}</a>}>
          <Table rows={d.cards} cols={[
            { h: t("dash.card"), c: (r) => r.cashBook.name },
            { h: t("dash.owed"), r: true, c: (r) => <Money v={r.owed} /> },
            { h: t("dash.available"), r: true, c: (r) => <Money v={r.available} /> },
            { h: t("dash.due"), c: (r) => r.due > 0 ? t("dash.dueBy", { amount: money(r.due), date: fmtDate(r.dueDate) }) : <span className="muted">—</span> },
          ]} />
        </Card>}
      </div>

      {d.reminders.length > 0 && <Card title={t("dash.reminders")} actions={<a href="#/lists/reminders">{t("dash.all")}</a>}>
        <Table rows={d.reminders} cols={[{ h: t("dash.date"), c: (r) => fmtDate(r.date) }, { h: t("dash.type"), c: (r) => r.type }, { h: t("dash.reminder"), c: (r) => r.title }, { h: t("dash.amount"), r: true, c: (r) => r.amount ? <Money v={r.amount} /> : "" }]} />
      </Card>}
    </Page>
  );
}
