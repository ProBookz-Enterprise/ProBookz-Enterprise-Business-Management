/* Scanned documents attached to a record (passport, visa, EID, licence, receipt…). */
import { useState } from "react";
import { api, download } from "./api";
import { act, fmtDT, toastErr, useApi } from "./lib";
import { ConfirmButton, ErrorBox, Loading } from "./ui";

export type ScanOwner = "entity-document" | "staff" | "tracked-document" | "office-document" | "expense" | "customer" | "company-employee";
interface FileRow { id: string; fileName: string; contentType: string; size: number; createdAt: string }

const kb = (n: number) => (n >= 1024 * 1024 ? (n / 1024 / 1024).toFixed(1) + " MB" : Math.max(1, Math.round(n / 1024)) + " KB");

/** List + upload + download + delete for one record. Accepts PDF, JPG, PNG, WEBP up to 10 MB (checked again by the API). */
export function Scans({ ownerType, ownerId, title = "Scans", onClose }: { ownerType: ScanOwner; ownerId: string; title?: string; onClose?: () => void }) {
  const { data, error, reload } = useApi<FileRow[]>(`/files?ownerType=${ownerType}&ownerId=${ownerId}`, [ownerType, ownerId]);
  const [busy, setBusy] = useState(false);
  const upload = async (files: FileList | null) => {
    if (!files?.length) return;
    setBusy(true);
    try {
      for (const f of Array.from(files)) {
        if (f.size > 10 * 1024 * 1024) { toastErr(new Error(`${f.name} is larger than 10 MB.`)); continue; }
        const form = new FormData();
        form.append("ownerType", ownerType);
        form.append("ownerId", ownerId);
        form.append("file", f);
        await api.upload("/files", form);
      }
      reload();
    } catch (e) { toastErr(e); } finally { setBusy(false); }
  };
  return (
    <div className="scans">
      <div className="row" style={{ justifyContent: "space-between" }}>
        <b>{title}</b>
        <span className="row">
          <label className="btn2 sm" style={{ cursor: "pointer" }}>
            {busy ? "Uploading…" : "+ Upload scan"}
            <input type="file" hidden multiple accept="application/pdf,image/jpeg,image/png,image/webp" capture="environment" disabled={busy} onChange={(e) => { upload(e.target.files); e.target.value = ""; }} />
          </label>
          {onClose && <button className="lnk" onClick={onClose}>Close</button>}
        </span>
      </div>
      {error && <ErrorBox error={error} />}
      {!data ? <Loading /> : data.length === 0 ? <p className="muted small">No scans yet. PDF, JPG, PNG or WEBP, up to 10 MB each. On a phone you can take a photo.</p> : (
        <ul className="scan-list">
          {data.map((f) => (
            <li key={f.id}>
              <button className="lnk" onClick={() => download(`/files/${f.id}`).catch(toastErr)}>{f.contentType === "application/pdf" ? "📄" : "🖼️"} {f.fileName}</button>
              <span className="muted small">{kb(f.size)} · {fmtDT(f.createdAt)}</span>
              <ConfirmButton label="Delete" confirm={`Delete ${f.fileName}?`} onClick={() => act(() => api.del(`/files/${f.id}`), "Deleted.").then(reload)} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
