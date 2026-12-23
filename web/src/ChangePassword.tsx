import { useState, type FormEvent } from "react";
import { ApiError, changePassword } from "./api";

type Props = {
  /** Con la contraseña temporal no hay otra cosa que hacer: no se puede cancelar. */
  forced: boolean;
  onDone: () => void;
  onCancel?: () => void;
};

/** Cambiar la contraseña: 12 caracteres o más, sin reglas de símbolos; STR rechaza las comunes. */
export default function ChangePassword({ forced, onDone, onCancel }: Props) {
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [repeat, setRepeat] = useState("");
  const [busy, setBusy] = useState(false);
  const [errors, setErrors] = useState<string[]>([]);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (next !== repeat) {
      setErrors(["Las dos contraseñas nuevas no coinciden."]);
      return;
    }
    setBusy(true);
    setErrors([]);
    try {
      await changePassword(current, next);
      onDone();
    } catch (err) {
      setErrors(err instanceof ApiError && err.errors.length > 0 ? err.errors : [err instanceof Error ? err.message : "No se pudo cambiar"]);
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className="panel auth-card" onSubmit={(e) => void submit(e)}>
      <h2>{forced ? "Cambia tu contraseña temporal" : "Cambiar contraseña"}</h2>
      <p className="hint">
        Usa al menos 12 caracteres. Una frase de varias palabras es fácil de recordar y difícil de adivinar.
      </p>
      <label>
        {forced ? "Contraseña temporal" : "Contraseña actual"}
        <input type="password" autoComplete="current-password" required value={current} onChange={(e) => setCurrent(e.target.value)} />
      </label>
      <label>
        Contraseña nueva
        <input type="password" autoComplete="new-password" required minLength={12} value={next} onChange={(e) => setNext(e.target.value)} />
      </label>
      <label>
        Repite la contraseña nueva
        <input type="password" autoComplete="new-password" required value={repeat} onChange={(e) => setRepeat(e.target.value)} />
      </label>
      {errors.length > 0 && (
        <div className="msg bad" role="alert">
          {errors.length === 1 ? errors[0] : <ul>{errors.map((m) => <li key={m}>{m}</li>)}</ul>}
        </div>
      )}
      <div className="row">
        <button type="submit" disabled={busy}>
          {busy ? "Guardando…" : "Guardar"}
        </button>
        {onCancel && (
          <button type="button" className="secondary" onClick={onCancel}>
            Cancelar
          </button>
        )}
      </div>
    </form>
  );
}
