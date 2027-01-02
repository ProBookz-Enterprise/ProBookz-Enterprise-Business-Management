import { formatDate, t } from "../i18n";
import { fmtDate, money, useApi, useAuth } from "../lib";
import { Icon } from "../icons";
import { FINANCE, FOCUS, MENU, OFFICE } from "../nav";
import { Badge, Card, D, ErrorBox, Figure, Loading, Money, Page, Stat, Strip, Table } from "../ui";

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

/** The next round number above a value, so that the axis of the chart has simple steps. */
const roundUp = (n: number) => { const p = 10 ** Math.floor(Math.log10(n)); return [1, 2, 4, 5, 8, 10].map((x) => x * p).find((x) => x >= n)!; };
const short = (n: number) => (n >= 1000 ? `${n / 1000}k` : String(n));

export function Dashboard() {
  const { biz, session, allows } = useAuth();
  const { data: d, error, reload } = useApi<Dash>("/dashboard");
  if (error && !d) return <Page title={t("dash.title")}><ErrorBox error={error} /><button className="btn2" onClick={reload}>{t("app.retry")}</button></Page>;
  if (!d) return <Page title={t("dash.title")}><Loading /></Page>;
  const office = allows({ roles: OFFICE }), seesMoney = allows({ module: "money", roles: OFFICE }), daily = allows({ module: "daily", roles: OFFICE });
  const tasks = (biz ? FOCUS[biz.role].tasks : []).flatMap((to) => MENU.flatMap((g) => g.items.filter((i) => i.to === to && allows(i)).map((i) => ({ ...i, icon: g.icon }))));
  const cash = d.cash.length > 0 && seesMoney, held = d.cash.reduce((a, r) => a + r.balance, 0);
  const profits = d.last7.some((x) => x.profit !== null);
  const top = roundUp(Math.max(1, ...d.last7.map((x) => Math.max(x.sales, x.profit ?? 0))));
  const attention = <Card title={t("dash.alerts")} sub={d.alerts.length > 0 && t("dash.alertsSub")}>
    {d.alerts.length === 0 ? <div className="alerts-none"><span className="tile green"><Icon name="check" /></span>{t("dash.clear")}</div> : (
      <ul className="alerts">{[...d.alerts].sort((a, b) => rank(a.level) - rank(b.level)).map((a, i) => {
        const level = rank(a.level), tone = (["red", "amber", "blue"] as const)[level];
        return <li key={i}>
          <span className={"tile " + tone}><Icon name={(["alert", "clock", "info"] as const)[level]} /></span>
          {a.link ? <a href={"#" + a.link}>{a.text}</a> : <span>{a.text}</span>}
          <Badge text={t((["dash.urgent", "dash.soon", "dash.info"] as const)[level])} tone={tone} />{a.link && <Icon name="chevron" className="chev" />}
        </li>;
      })}</ul>
    )}
  </Card>;
  const frequent = tasks.length > 0 && <Card title={t("dash.tasks")} sub={biz && t("dash.tasksFor", { role: t(`role.${biz.role}`) })}>
    <div className="tasks">{tasks.map((i) => <a key={i.to} href={"#" + i.to}><Icon name={i.icon} />{t(i.label)}</a>)}</div>
  </Card>;
  // staff and PRO get no amounts here; their counts are then the key figures
  const figures = [d.todaySales, d.collectedToday, d.receivable, d.monthNet].some((x) => x !== null);
  const more = [
    ...(d.todayProfit !== null ? [{ icon: "trend" as const, label: t("dash.profit"), value: money(d.todayProfit) }] : []),
    { icon: "service" as const, label: t("dash.pending"), value: d.pendingWork, sub: d.overdueWork ? <a className="neg" href="#/work?show=overdue">{t("dash.overdue", { n: d.overdueWork })}</a> : <a href="#/work">{t("dash.noneOverdue")}</a> },
    ...(d.waitingApproval > 0 ? [{ icon: "clock" as const, label: t("dash.waiting"), value: d.waitingApproval, sub: <a href="#/data-pool?status=waiting">{t("dash.review")}</a> }] : []),
  ];
  return (
    <Page title={t("dash.title")} sub={t("dash.overview", { date: fmtDate(d.today) })} actions={office && !session?.readOnly && <>
      {allows({ module: "sales" }) && <a className="btn2" href="#/invoices/new">{t("dash.newInvoice")}</a>}
      {allows({ module: "daily" }) && <a className="btn" href="#/quick">{t("dash.quick")}</a>}
    </>}>
      {figures && <div className="grid kpi">
        {d.todaySales !== null && <Stat label={t("dash.sales")} value={money(d.todaySales)} sub={t("dash.entries", { n: d.todayCount ?? 0 })} to={daily ? `/data-pool?from=${d.today}&to=${d.today}` : undefined} />}
        {d.collectedToday !== null && <Stat label={t("dash.collected")} value={money(d.collectedToday)} sub={seesMoney && t("nav.payments")} to={seesMoney ? "/payments" : undefined} />}
        {d.receivable !== null && <Stat label={t("dash.owe")} value={money(d.receivable)} sub={t("nav.receivables")} to="/receivables" />}
        {d.monthNet !== null && <Stat label={t("dash.monthNet")} value={money(d.monthNet)} tone={d.monthNet < 0 ? "red" : undefined} sub={t("dash.monthSub", { profit: money(d.monthProfit), expenses: money(d.monthExpenses) })} to={allows({ module: "reports", roles: FINANCE }) ? "/reports/pl" : undefined} />}
      </div>}
      {figures ? <Strip items={more} /> : <div className="grid kpi">{more.map((i) => <Stat key={i.label} label={i.label} value={i.value} sub={i.sub} />)}</div>}

      {cash && <Card title={t("dash.position")} sub={t("dash.positionSub", { date: fmtDate(d.today) })} actions={<a className="more" href="#/cash-books">{t("nav.cashBooks")}</a>}>
        <div className="position">
          <div className="lead"><small>{t("dash.inAccounts")}</small><b className={held < 0 ? "neg" : ""}><Figure value={money(held)} /></b></div>
          <ul>{d.cash.map((r) => <li key={r.id}><a href={`#/cash-books/${r.id}`}>{r.name}</a><Money v={r.balance} /></li>)}</ul>
        </div>
      </Card>}

      {d.last7.length > 0 ? <div className="cols2 lead">
        <Card title={t("dash.week")} sub={t("dash.weekSub", { from: fmtDate(d.last7[0].date), to: fmtDate(d.last7[d.last7.length - 1].date) })} actions={daily && <a className="more" href={`#/data-pool?from=${d.last7[0].date}&to=${d.today}`}>{t("nav.dataPool")}</a>}>
          {profits && <div className="legend"><span>{t("dash.legendSales")}</span><span className="p">{t("dash.legendProfit")}</span></div>}
          <div className="chart">
            <div className="axis" aria-hidden="true">{[4, 3, 2, 1, 0].map((x) => <span key={x}>{short((top * x) / 4)}</span>)}</div>
            <div className="bars">
              {d.last7.map((x) => {
                const label = x.profit === null ? t("dash.bar", { date: fmtDate(x.date), sales: money(x.sales) }) : t("dash.barProfit", { date: fmtDate(x.date), sales: money(x.sales), profit: money(x.profit) });
                const tall = (v: number) => ({ height: `${(Math.max(0, v) / top) * 100}%` });
                return (
                  <div key={x.date} className="bar-col" title={label} role="img" aria-label={label}>
                    <div className="pair"><div className="bar" style={tall(x.sales)}>{x.sales ? <span className="bar-value num">{money(x.sales)}</span> : null}</div>{profits && <div className={"bar p" + ((x.profit ?? 0) < 0 ? " loss" : "")} style={tall(x.profit ?? 0)} />}</div>
                    <div className="bar-day">{formatDate(new Date(x.date + "T00:00"), { day: "2-digit", month: "short" })}</div>
                  </div>
                );
              })}
            </div>
          </div>
        </Card>
        {attention}
      </div> : <div className="cols2 lead">{attention}{frequent}</div>}
      {d.last7.length > 0 && frequent}

      <div className="cols2">
        {d.cards.length > 0 && <Card title={t("dash.card1")} actions={<a className="more" href="#/cards">{t("nav.cards")}</a>}>
          <Table rows={d.cards} cols={[
            { h: t("dash.card"), c: (r) => r.cashBook.name },
            { h: t("dash.owed"), r: true, c: (r) => <Money v={r.owed} /> },
            { h: t("dash.available"), r: true, c: (r) => <Money v={r.available} /> },
            { h: t("dash.due"), c: (r) => r.due > 0 ? t("dash.dueBy", { amount: money(r.due), date: fmtDate(r.dueDate) }) : <span className="muted">—</span> },
          ]} />
        </Card>}
        {d.reminders.length > 0 && <Card title={t("dash.reminders")} actions={<a className="more" href="#/lists/reminders">{t("dash.all")}</a>}>
          <Table rows={d.reminders} cols={[{ h: t("dash.date"), c: (r) => <D v={r.date} /> }, { h: t("dash.type"), c: (r) => r.type }, { h: t("dash.reminder"), c: (r) => r.title }, { h: t("dash.amount"), r: true, c: (r) => r.amount ? <Money v={r.amount} /> : "" }]} />
        </Card>}
      </div>
    </Page>
  );
}
/** 0 urgent, 1 soon, 2 information: the order and the look of an alert */
const rank = (level: string) => (level === "neg" || level === "danger" ? 0 : level === "warn" ? 1 : 2);
