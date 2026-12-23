import { useState, type FormEvent } from "react";
import { ApiError } from "./api";
import type { Session } from "./session";

/** Inicio de sesión. No dice si el usuario existe: el mensaje es el mismo para usuario y contraseña. */
export default function Login({ session }: { session: Session }) {
  const [userName, setUserName] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await session.login(userName.trim(), password);
    } catch (err) {
      if (err instanceof ApiError && err.status === 423) {
        const until = (err.body as { until?: string } | null)?.until;
        setError(
          until
            ? `${err.message} Podrás intentar a las ${new Date(until).toLocaleTimeString("es-MX", { hour: "2-digit", minute: "2-digit" })}.`
            : err.message,
        );
      } else setError(err instanceof Error ? err.message : "No se pudo iniciar sesión");
      setPassword("");
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="auth">
      <form className="panel auth-card" onSubmit={(e) => void submit(e)}>
        <h1>
          STR <span>Trazabilidad</span>
        </h1>
        {session.expired && <p className="msg warn">Tu sesión se cerró. Vuelve a entrar.</p>}
        {session.unreachable && (
          <p className="msg warn" role="status">
            No se pudo contactar a STR. Se vuelve a intentar solo cada 15 segundos; si tu sesión sigue abierta, el
            dashboard regresa sin que escribas la contraseña.
          </p>
        )}
        <label>
          Usuario
          <input
            name="username"
            autoComplete="username"
            autoCapitalize="none"
            autoCorrect="off"
            spellCheck={false}
            required
            value={userName}
            onChange={(e) => setUserName(e.target.value)}
            autoFocus
          />
        </label>
        <label>
          Contraseña
          <input
            name="password"
            type="password"
            autoComplete="current-password"
            required
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </label>
        {error && (
          <p className="msg bad" role="alert">
            {error}
          </p>
        )}
        <button type="submit" disabled={busy}>
          {busy ? "Entrando…" : "Entrar"}
        </button>
        <p className="hint">¿Olvidaste tu contraseña? Pídele a un administrador de STR que te dé una temporal.</p>
      </form>
    </main>
  );
}
