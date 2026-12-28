import { useEffect, useState, type FormEvent } from "react";
import { api, type Session } from "../api";
import { go, toastErr, useAuth } from "../lib";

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
        <div><h1>ProBookz</h1><p className="muted">Sign in to your business</p></div>
        <label>Email<input type="email" required autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} /></label>
        <label>Password<input type="password" required autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
        <button className="btn" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</button>
        <p className="muted small">Forgot your password? Ask your business owner for a reset link, or contact ProBookz support.</p>
        <p className="muted small">New business? <a href="#/register">Start a free trial</a></p>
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
        <div><h1>Start your free trial</h1><p className="muted">ProBookz for typing centres and business service offices.</p></div>
        <label>Business name<input required value={v.businessName} onChange={set("businessName")} /></label>
        <label>Your name<input required value={v.name} onChange={set("name")} /></label>
        <label>Email<input type="email" required autoComplete="username" value={v.email} onChange={set("email")} /></label>
        <label>Password (8+ characters)<input type="password" required minLength={8} autoComplete="new-password" value={v.password} onChange={set("password")} /></label>
        <button className="btn" disabled={busy}>{busy ? "Creating…" : "Create my business"}</button>
        <p className="muted small">Already have an account? <a href="#/">Sign in</a></p>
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
        <h1>Join ProBookz</h1>
        {error && <div className="err-box">{error}</div>}
        {info && <>
          <p>You were invited to <b>{info.business}</b> as <b>{info.role}</b> ({info.email}).</p>
          {!info.hasAccount && <label>Your name<input required value={name} onChange={(e) => setName(e.target.value)} /></label>}
          <label>{info.hasAccount ? "Your ProBookz password" : "Choose a password (8+ characters)"}
            <input type="password" required minLength={info.hasAccount ? 1 : 8} value={password} onChange={(e) => setPassword(e.target.value)} /></label>
          <button className="btn">Join {info.business}</button>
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
    if (password !== again) { toastErr(new Error("The two passwords are not the same.")); return; }
    setBusy(true);
    try { const r = await api.post<AuthResult>("/auth/reset", { token, password }); signIn(r.accessToken, r.session); go("/"); }
    catch (err) { toastErr(err); } finally { setBusy(false); }
  };
  return (
    <div className="auth">
      <form className="card form g1" onSubmit={submit}>
        <h1>Set a new password</h1>
        {error && <><div className="err-box">{error}</div><a href="#/">Back to sign in</a></>}
        {info && <>
          <p>For <b>{info.name}</b> ({info.email})</p>
          <label>New password (8+ characters)<input type="password" required minLength={8} autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
          <label>Type it again<input type="password" required minLength={8} autoComplete="new-password" value={again} onChange={(e) => setAgain(e.target.value)} /></label>
          <button className="btn" disabled={busy}>{busy ? "Saving…" : "Save and sign in"}</button>
        </>}
      </form>
    </div>
  );
}
