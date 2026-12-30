import { useEffect, useState, type FormEvent } from "react";
import { api, type Session } from "../api";
import { t } from "../i18n";
import { go, toastErr, useAuth } from "../lib";
import type { Key } from "../locales/en";

type AuthResult = { accessToken: string; session: Session };

export function Login() {
  const { signIn } = useAuth();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true);
    try { const r = await api.post<AuthResult>("/auth/login", { email, password }); signIn(r.accessToken, r.session); go("/"); }
    catch (err) { toastErr(err); } finally { setBusy(false); }
  };
  return (
    <div className="auth">
      <form className="card form g1" onSubmit={submit}>
        <div><h1>{t("app.name")}</h1><p className="muted">{t("auth.signInTo")}</p></div>
        <label>{t("auth.email")}<input type="email" required autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} /></label>
        <label>{t("auth.password")}<input type="password" required autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
        <button className="btn" disabled={busy}>{busy ? t("auth.signingIn") : t("auth.signIn")}</button>
        <p className="muted small">{t("auth.forgot")}</p>
        <p className="muted small">{t("auth.newBusiness")} <a href="#/register">{t("auth.startTrial")}</a></p>
      </form>
    </div>
  );
}

export function Register() {
  const { signIn } = useAuth();
  const [v, setV] = useState({ businessName: "", name: "", email: "", password: "" });
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof v) => (e: React.ChangeEvent<HTMLInputElement>) => setV({ ...v, [k]: e.target.value });
  const submit = async (e: FormEvent) => {
    e.preventDefault(); setBusy(true);
    try { const r = await api.post<AuthResult>("/auth/register", v); signIn(r.accessToken, r.session); go("/settings"); }
    catch (err) { toastErr(err); } finally { setBusy(false); }
  };
  return (
    <div className="auth">
      <form className="card form g1" onSubmit={submit}>
        <div><h1>{t("auth.trialTitle")}</h1><p className="muted">{t("auth.trialHelp")}</p></div>
        <label>{t("auth.businessName")}<input required value={v.businessName} onChange={set("businessName")} /></label>
        <label>{t("auth.yourName")}<input required value={v.name} onChange={set("name")} /></label>
        <label>{t("auth.email")}<input type="email" required autoComplete="username" value={v.email} onChange={set("email")} /></label>
        <label>{t("auth.password8")}<input type="password" required minLength={8} autoComplete="new-password" value={v.password} onChange={set("password")} /></label>
        <button className="btn" disabled={busy}>{busy ? t("auth.creating") : t("auth.create")}</button>
        <p className="muted small">{t("auth.haveAccount")} <a href="#/">{t("auth.signIn")}</a></p>
      </form>
    </div>
  );
}

export function AcceptInvite({ token }: { token: string }) {
  const { signIn } = useAuth();
  const [info, setInfo] = useState<{ email: string; role: string; business: string; hasAccount: boolean } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [name, setName] = useState("");
  const [password, setPassword] = useState("");
  useEffect(() => { api.get<typeof info>(`/auth/invite/${encodeURIComponent(token)}`).then(setInfo).catch((e) => setError(e.message)); }, [token]);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    try { const r = await api.post<AuthResult>("/auth/accept-invite", { token, name, password }); signIn(r.accessToken, r.session); go("/"); }
    catch (err) { toastErr(err); }
  };
  return (
    <div className="auth">
      <form className="card form g1" onSubmit={submit}>
        <h1>{t("auth.join")}</h1>
        {error && <div className="err-box" role="alert">{error}</div>}
        {info && <>
          <p>{t("auth.invited", { business: info.business, role: t(`role.${info.role}` as Key), email: info.email })}</p>
          {!info.hasAccount && <label>{t("auth.yourName")}<input required value={name} onChange={(e) => setName(e.target.value)} /></label>}
          <label>{info.hasAccount ? t("auth.existingPassword") : t("auth.choosePassword")}
            <input type="password" required minLength={info.hasAccount ? 1 : 8} value={password} onChange={(e) => setPassword(e.target.value)} /></label>
          <button className="btn">{t("auth.joinBusiness", { business: info.business })}</button>
        </>}
      </form>
    </div>
  );
}

export function ResetPassword({ token }: { token: string }) {
  const { signIn } = useAuth();
  const [info, setInfo] = useState<{ email: string; name: string } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [password, setPassword] = useState("");
  const [again, setAgain] = useState("");
  const [busy, setBusy] = useState(false);
  useEffect(() => { api.get<{ email: string; name: string }>(`/auth/reset/${encodeURIComponent(token)}`).then(setInfo).catch((e) => setError(e.message)); }, [token]);
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (password !== again) { toastErr(new Error(t("auth.notSame"))); return; }
    setBusy(true);
    try { const r = await api.post<AuthResult>("/auth/reset", { token, password }); signIn(r.accessToken, r.session); go("/"); }
    catch (err) { toastErr(err); } finally { setBusy(false); }
  };
  return (
    <div className="auth">
      <form className="card form g1" onSubmit={submit}>
        <h1>{t("auth.newPasswordTitle")}</h1>
        {error && <><div className="err-box" role="alert">{error}</div><a href="#/">{t("auth.backToSignIn")}</a></>}
        {info && <>
          <p>{t("auth.for", { name: info.name, email: info.email })}</p>
          <label>{t("auth.newPassword")}<input type="password" required minLength={8} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
          <label>{t("auth.again")}<input type="password" required minLength={8} autoComplete="new-password" value={again} onChange={(e) => setAgain(e.target.value)} /></label>
          <button className="btn" disabled={busy}>{busy ? t("ui.saving") : t("auth.saveSignIn")}</button>
        </>}
      </form>
    </div>
  );
}
