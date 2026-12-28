import { fmtDate, money, useApi, useAuth } from "../lib";
import { Badge, Card, ErrorBox, Loading, Money, Page, Stat, Table } from "../ui";

interface Dash {
  today: string; todaySales: number; todayCount: number; todayProfit: number | null; collectedToday: number;
  monthProfit: number | null; monthExpenses: number | null; monthNet: number | null; receivable: number;
  cash: { id: string; name: string; balance: number }[];
  cards: { cashBook: { id: string; name: string }; owed: number; available: number; usedPercent: number; state: string; due: number; dueDate: string | null; alert: boolean }[];
  pendingWork: number; overdueWork: number; waitingApproval: number;
  last7: { date: string; sales: number; profit: number }[];
  alerts: { level: string; text: string; link: string }[];
  reminders: { id: string; date: string; title: string; type: string; amount: number | null }[];
}

export function Dashboard() {
  const { biz, has } = useAuth();
  const { data: d, error } = useApi<Dash>("/dashboard");
  if (error) return <Page title="Dashboard"><ErrorBox error={error} /></Page>;
  if (!d) return <Page title="Dashboard"><Loading /></Page>;
  const max = Math.max(1, ...d.last7.map((x) => x.sales));
  return (
    <Page title={`Good day${biz ? ", " + biz.name : ""}`} actions={has("daily") && <><a className="btn" href="#/quick">+ Quick entry</a><a className="btn2" href="#/invoices/new">New invoice</a></>}>
      <div className="grid">
        <Stat label="Today's sales" value={money(d.todaySales)} sub={`${d.todayCount} entries`} />
        {d.todayProfit !== null && <Stat label="Today's profit" value={money(d.todayProfit)} tone="green" />}
        <Stat label="Collected today" value={money(d.collectedToday)} />
        <Stat label="Customers owe" value={money(d.receivable)} tone="amber" sub={<a href="#/receivables">Receivables</a>} />
        {d.monthNet !== null && <Stat label="This month net" value={money(d.monthNet)} tone={d.monthNet < 0 ? "red" : "green"} sub={`Profit ${money(d.monthProfit)} · expenses ${money(d.monthExpenses)}`} />}
        <Stat label="Pending work" value={d.pendingWork} sub={d.overdueWork ? <span className="neg">{d.overdueWork} overdue</span> : "none overdue"} />
        {d.waitingApproval > 0 && <Stat label="Waiting approval" value={d.waitingApproval} tone="amber" sub={<a href="#/data-pool?status=waiting">Review</a>} />}
      </div>

      <div className="cols2">
        <Card title="Alerts">
          {d.alerts.length === 0 ? <div className="muted">All clear.</div> : (
            <ul className="alerts">{d.alerts.map((a, i) => (
              <li key={i}><Badge text={a.level === "neg" || a.level === "danger" ? "Urgent" : a.level === "warn" ? "Soon" : "Info"} tone={a.level === "neg" || a.level === "danger" ? "red" : a.level === "warn" ? "amber" : "blue"} /> {a.link ? <a href={"#" + a.link}>{a.text}</a> : a.text}</li>
            ))}</ul>
          )}
        </Card>
        <Card title="Last 7 days">
          <div className="bars">
            {d.last7.map((x) => (
              <div key={x.date} className="bar-col" title={`${fmtDate(x.date)}: sales ${money(x.sales)}, profit ${money(x.profit)}`}>
                <div className="bar" style={{ height: `${(x.sales / max) * 120}px` }} />
                <div className="small muted">{x.date.slice(8)}</div>
              </div>
            ))}
          </div>
        </Card>
      </div>

      <div className="cols2">
        {has("money") && <Card title="Cash & bank" actions={<a href="#/cash-books">All</a>}>
          <Table rows={d.cash} cols={[{ h: "Account", c: (r) => <a href={`#/cash-books/${r.id}`}>{r.name}</a> }, { h: "Balance", r: true, c: (r) => <Money v={r.balance} />, total: (rs) => rs.reduce((a, r) => a + r.balance, 0) }]} />
        </Card>}
        {has("banking") && d.cards.length > 0 && <Card title="Credit cards" actions={<a href="#/cards">All</a>}>
          <Table rows={d.cards} cols={[
            { h: "Card", c: (r) => r.cashBook.name },
            { h: "Owed", r: true, c: (r) => <Money v={r.owed} /> },
            { h: "Available", r: true, c: (r) => <Money v={r.available} /> },
            { h: "Due", c: (r) => r.due > 0 ? <>{money(r.due)} by {fmtDate(r.dueDate)}</> : <span className="muted">—</span> },
          ]} />
        </Card>}
      </div>

      {d.reminders.length > 0 && <Card title="Reminders" actions={<a href="#/lists/reminders">All</a>}>
        <Table rows={d.reminders} cols={[{ h: "Date", c: (r) => fmtDate(r.date) }, { h: "Type", c: (r) => r.type }, { h: "Reminder", c: (r) => r.title }, { h: "Amount", r: true, c: (r) => r.amount ? <Money v={r.amount} /> : "" }]} />
      </Card>}
    </Page>
  );
}
