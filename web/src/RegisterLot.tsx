import { useState, type FormEvent } from "react";
import { registerLotDetailed, type Overview, type RegisteredLot } from "./api";
import { when } from "./format";

const MAX_CODE = 100;

/** El aviso sale de lo que contestó STR, no del overview: un lote cerrado puede no estar entre los 20 recientes. */
function outcome(lot: RegisteredLot): { text: string; ok: boolean } {
  if (lot.created) return { text: `Lote ${lot.code} registrado. STR valida los bins que lleguen con ese código.`, ok: true };
  if (lot.status === "Closed")
    return {
      // No se recomienda liberarlos: liberar un bin de un lote cerrado lo reabre, y qué hacer está sin decidir (E15).
      text: `El lote ${lot.code} ya existe y está cerrado; no cambió nada. Sus bins se quedan en revisión: liberar uno reabre el lote (pendiente de decidir, E15).`,
      ok: false,
    };
  return { text: `El lote ${lot.code} ya estaba registrado; no cambió nada.`, ok: true };
}

type Props = {
  data: Overview;
  /** Vuelve a pedir el overview para que el lote nuevo aparezca sin esperar al tiempo real. */
  onRegistered: () => void;
};

/**
 * Registrar los lotes que se esperan en la línea (PROVISIONAL: STR valida contra sus lotes registrados, E1). Solo para
 * Supervisor, el mismo rol que pide `POST /api/lots`. Reemplaza el paso 0 del simulador, que se quita antes de producción.
 */
export default function RegisterLot({ data, onRegistered }: Props) {
  const [code, setCode] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  // Los registrados que todavía no corren, de los 20 lotes más recientes: para ver si ya se capturó uno.
  const waiting = data.lots.filter((l) => l.status === "Pending");

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const trimmed = code.trim();
    if (!trimmed) return;
    setBusy(true);
    setMessage(null);
    try {
      setMessage(outcome(await registerLotDetailed(trimmed)));
      setCode("");
      onRegistered();
    } catch (err) {
      setMessage({ text: err instanceof Error ? err.message : "No se pudo registrar el lote.", ok: false });
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="panel register-lot">
      <h2>Registrar lote</h2>
      <p className="hint">
        Escribe el código tal como viene en la etiqueta del bin. Un bin cuyo lote no está registrado se detiene en
        revisión.
      </p>
      <form onSubmit={(e) => void submit(e)}>
        <label htmlFor="register-lot-code">Código de lote</label>
        <input
          id="register-lot-code"
          value={code}
          maxLength={MAX_CODE}
          autoComplete="off"
          onChange={(e) => setCode(e.target.value)}
        />
        <button disabled={busy || !code.trim()}>Registrar</button>
      </form>
      {message && (
        <p className={`msg ${message.ok ? "ok" : "bad"}`} role="status">
          {message.text}
        </p>
      )}
      {waiting.length > 0 && (
        <>
          <h3>Registrados que todavía no corren</h3>
          <ul className="lot-list">
            {waiting.map((l) => (
              <li key={l.id}>
                <b>{l.code}</b> <small>{when(l.createdAt)}</small>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}
