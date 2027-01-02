/* Line icons for the menu and the dashboard. They only decorate: the text next to them carries the meaning. */
const PATHS = {
  home: "M3 11l9-7 9 7M5.5 9.5V20h13V9.5M10 20v-6h4v6",
  sales: "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8ZM4 20.5c1-4 4.2-6 8-6s7 2 8 6",
  service: "M9 4h6v3H9zM9 5.5H5.5v15h13v-15H15M9 12h6M9 16h4",
  finance: "M3 6.5h18v12H3zM3 10.5h18M15.5 15h2.5",
  accounting: "M5 3.5h14v17H5zM8.5 7.5h7M8.5 12h.01M12 12h.01M15.5 12h.01M8.5 16h.01M12 16h.01M15.5 16h.01",
  documents: "M6 3.5h8l4 4v13H6zM14 3.5v4h4M9 12h6M9 16h6",
  hr: "M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7ZM2.5 20c.7-3.8 3.2-5.7 6.5-5.7s5.8 1.9 6.5 5.7M16 4.5a3.3 3.3 0 0 1 0 6M18 14.8c1.9.8 3.1 2.5 3.5 5.2",
  customer: "M4 5h16v11.5H10.5L6 20.5v-4H4zM8 9.5h8M8 12.5h5",
  business: "M4 20.5V4.5h9v16M13 9.5h7v11M2.5 20.5h19M7 8.5h3M7 12.5h3M7 16.5h3M16 13h1.5M16 16.5h1.5",
  search: "M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14ZM16 16l4.5 4.5",
  menu: "M4 6.5h16M4 12h16M4 17.5h16",
  out: "M10 4H5v16h5M14 8l4 4-4 4M18 12H9",
  alert: "M12 4 2.8 20h18.4zM12 10v4.5M12 17.3h.01",
  clock: "M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17ZM12 7.5V12l3 2",
  info: "M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17ZM12 11v5M12 8h.01",
  check: "M12 20.5a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17ZM8.3 12.2l2.5 2.5 4.9-5.2",
  trend: "M3.5 17 9.5 11l4 4 7-7.5M15.5 7.5h5v5",
  empty: "M4 13.5 6.5 5h11l2.5 8.5V19H4zM4 13.5h4.5l1.2 2.3h4.6l1.2-2.3H20",
  chevron: "M9 5.5l6.5 6.5L9 18.5",
} as const;
export type IconName = keyof typeof PATHS;
export const Icon = ({ name, className = "" }: { name: IconName; className?: string }) => (
  <svg className={"ico " + className} viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d={PATHS[name]} /></svg>
);
