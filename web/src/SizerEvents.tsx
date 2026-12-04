import { useEffect, useRef, useState } from "react";
import { getSizerEvents, type InboxState, type PackOutcome, type SizerEventView } from "./api";

const TYPES: { value: string; label: string }[] = [
  { value: "", label: "Todos" },
  { value: "PackComplete", label: "PackComplete" },
  { value: "BatchChange", label: "BatchChange" },
  { value: "BatchChangeStarted", label: "BatchChangeStarted" },
  { value: "BatchStageChanged", label: "BatchStageChanged" },
  { value: "unparsed", label: "Formato no reconocido" },
];

const STATE: Record<InboxState, { label: string; cls: string }> = {
  Processed: { label: "procesado", cls: "ok" },
  Pending: { label: "en cola", cls: "warn" },
  Retrying: { label: "reintentando", cls: "warn" },
  Abandoned: { label: "abandonado", cls: "bad" },
};

const OUTCOME: Record<PackOutcome, { label: string; cls: string }> = {
  Registered: { label: "quedó como pack", cls: "ok" },
  OutletWithoutBin: { label: "ignorado: la salida no llena bins", cls: "" },
  NotProcessedYet: { label: "todavía no se procesa", cls: "warn" },
  NotRegistered: { label: "no quedó como pack", cls: "bad" },
};

const time = (iso: string) => new Date(iso).toLocaleTimeString();
const kg = (n: number) => `${n.toFixed(3)} kg`;

function pretty(payload: string) {
  try {
    return JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return payload;
  }
}

function Summary({ e }: { e: SizerEventView }) {
  if (e.pack) {
    const p = e.pack;
    const o = OUTCOME[p.outcome];
    return (
      <>
        <div>
          {p.outletName || `salida ${p.outletId}`} · {p.productName} · {p.fruitCount} frutas · {kg(p.weightKg)}
        </div>
        <div>
          <small>
            {p.lots.map((l) => `${l.batchName || l.sizerBatchId}: ${l.fruitCount} frutas, ${kg(l.weightKg)}`).join(" · ")}
          </small>
        </div>
        <span className={`pill ${o.cls}`}>{o.label}</span>
      </>
    );
  }
  if (e.batch) {
    return (
      <div>
        lote {e.batch.batchId ?? "?"}
        {e.batch.stage && <> · {e.batch.stage}</>}
        {e.batch.batchGuid && <small> {e.batch.batchGuid}</small>}
      </div>
    );
  }
  if (e.eventType === "unparsed") return <span className="pill bad">formato no reconocido</span>;
  return <small>sin resumen</small>;
}

/** Lo que mandó el Sizer, tal como llegó, y qué hizo STR con cada evento. No consulta al Sizer. */
export default function SizerEvents({ refreshKey }: { refreshKey: unknown }) {
  const [type, setType] = useState("");
  const [events, setEvents] = useState<SizerEventView[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  // Solo cuenta la respuesta de la consulta más reciente.
  const latest = useRef(0);

  useEffect(() => {
    const id = ++latest.current;
    getSizerEvents(type)
      .then((result) => {
        if (id !== latest.current) return;
        setEvents(result);
        setError(null);
      })
      .catch((e: unknown) => {
        if (id === latest.current) setError(e instanceof Error ? e.message : "No se pudo consultar STR");
      });
  }, [type, refreshKey]);

  return (
    <section className="panel sizer-events">
      <h2>Eventos del Sizer</h2>
      <div className="row">
        <select id="sizer-event-type" aria-label="Tipo de evento" value={type} onChange={(e) => setType(e.target.value)}>
          {TYPES.map((t) => (
            <option key={t.value} value={t.value}>{t.label}</option>
          ))}
        </select>
        <small>Los últimos 50, tal como llegaron. Se leen de STR, no del Sizer.</small>
      </div>

      {error && <p className="msg bad">{error}</p>}

      <table>
        <thead><tr><th>Llegó</th><th>Evento</th><th>Resumen</th><th>Estado</th></tr></thead>
        <tbody>
          {events?.map((e) => (
            <tr key={e.id}>
              <td>{time(e.receivedAt)}</td>
              <td>
                {e.eventType}
                {e.sizerEventId !== null && <small> #{e.sizerEventId}</small>}
              </td>
              <td className="summary">
                <Summary e={e} />
                <details>
                  <summary>JSON</summary>
                  <pre>{pretty(e.payload)}</pre>
                </details>
              </td>
              <td>
                <span className={`pill ${STATE[e.state].cls}`}>{STATE[e.state].label}</span>
                {e.attempts > 0 && <small> {e.attempts} intentos</small>}
                {e.lastError && <div><small>{e.lastError}</small></div>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      {events?.length === 0 && <p className="hint">Todavía no ha llegado nada del Sizer.</p>}
    </section>
  );
}
