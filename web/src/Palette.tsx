/* Search (Ctrl+K) and the New list. A native <dialog> keeps the keyboard focus inside and closes with Escape. */
import { useEffect, useMemo, useRef, useState } from "react";
import { api, qs } from "./api";
import { t } from "./i18n";
import { go, useAuth } from "./lib";
import type { Key } from "./locales/en";
import { NEW_ITEMS, menuFor } from "./nav";

interface Hit { group: string; title: string; detail: string; link: string }
interface Option { group: string; title: string; detail: string; link: string }

export function Palette({ mode, onClose }: { mode: "search" | "new"; onClose: () => void }) {
  const { allows, role } = useAuth();
  const dialog = useRef<HTMLDialogElement>(null);
  const [q, setQ] = useState("");
  const [found, setFound] = useState<{ q: string; hits: Hit[]; error?: string } | null>(null);
  const [at, setAt] = useState(0);
  const text = q.trim();

  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    dialog.current?.showModal();
    return () => before?.focus?.();
  }, []);

  useEffect(() => {
    if (mode !== "search" || text.length < 2) return;
    let current = true;
    const timer = setTimeout(() => {
      api.get<Hit[]>(`/search${qs({ q: text })}`)
        .then((hits) => current && setFound({ q: text, hits }))
        .catch((e) => current && setFound({ q: text, hits: [], error: e instanceof Error ? e.message : String(e) }));
    }, 200);
    return () => { current = false; clearTimeout(timer); };
  }, [mode, text]);

  const options = useMemo<Option[]>(() => {
    if (mode === "new") return NEW_ITEMS.filter(allows).map((i) => ({ group: "", title: t(i.label), detail: "", link: i.to }));
    if (text.length < 2) return [];
    const pages = (role ? menuFor(role) : []).flatMap(([group, items]) => items.filter(allows).map((i) => ({ group: t("search.pages"), title: t(i.label), detail: group ? t(group) : "", link: i.to })))
      .filter((p) => p.title.toLowerCase().includes(text.toLowerCase())).slice(0, 5);
    // results of an older text are never shown under a newer one
    const hits = found?.q === text ? found.hits.map((h) => ({ ...h, group: t(`search.${h.group}` as Key) })) : [];
    return [...hits, ...pages];
  }, [mode, text, found, allows, role]);
  useEffect(() => setAt(0), [text]);

  const open = (o: Option | undefined) => { if (o) { onClose(); go(o.link); } };
  const busy = mode === "search" && text.length >= 2 && found?.q !== text;
  const error = found?.q === text ? found.error : undefined;
  const onKey = (e: React.KeyboardEvent) => {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      if (options.length) setAt((at + (e.key === "ArrowDown" ? 1 : options.length - 1)) % options.length);
    } else if (e.key === "Enter" && !(e.target instanceof HTMLButtonElement)) { e.preventDefault(); open(options[at]); }
  };

  return (
    <dialog ref={dialog} className="palette" aria-label={t(mode === "new" ? "new.title" : "search.title")} onClose={onClose} onKeyDown={onKey} onClick={(e) => e.target === dialog.current && onClose()}>
      <div className="palette-head">
        {mode === "search"
          ? <input autoFocus role="combobox" aria-expanded={options.length > 0} aria-controls="palette-list" aria-activedescendant={options[at] ? `opt-${at}` : undefined} aria-label={t("search.title")}
              placeholder={t("search.placeholder")} value={q} maxLength={80} onChange={(e) => setQ(e.target.value)} />
          : <h2>{t("new.title")}</h2>}
        <button className="btn2 sm" onClick={onClose}>{t("search.close")}</button>
      </div>
      {error && <div className="err-box" role="alert">{error}</div>}
      <ul id="palette-list" role="listbox" aria-label={t(mode === "new" ? "new.title" : "search.title")} tabIndex={mode === "new" ? 0 : -1} autoFocus={mode === "new"} aria-activedescendant={mode === "new" && options[at] ? `opt-${at}` : undefined}>
        {options.map((o, i) => (
          <li key={o.group + o.link + i} id={`opt-${i}`} role="option" aria-selected={i === at} className={i === at ? "on" : ""} onMouseMove={() => i !== at && setAt(i)} onClick={() => open(o)}>
            <span><b>{o.title}</b>{o.detail && <span className="muted"> · {o.detail}</span>}</span>
            {o.group && <span className="badge">{o.group}</span>}
          </li>
        ))}
      </ul>
      <div className="muted small" role="status">
        {mode === "search" && (text.length < 2 ? t("search.hint") : busy ? t("search.busy") : !options.length && !error ? t("search.none", { q: text }) : "")}
      </div>
    </dialog>
  );
}
