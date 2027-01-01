import { useEffect, useRef, useState } from "react";
import { getSizerEvents, type InboxState, type PackOutcome, type SizerEventView } from "./api";
import { count, kg3, pretty, when } from "./format";
import Table from "./Table";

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

// Los avisos de SignalR solo salen cuando un evento se procesa bien: un evento que entra a la cola, falla o se
// abandona no avisa. Por eso el panel también se refresca solo, mientras su vista está abierta y la pestaña a la
// vista. Lee STR, no el Sizer.
const POLL_MS = 5000;

function Summary({ e }: { e: SizerEventView }) {
  if (e.pack) {
    const p = e.pack;
    const o = OUTCOME[p.outcome];
    return (
      <>
        <div>
          {p.outletName || `salida ${p.outletId}`} · {p.productName} · {count(p.fruitCount)} frutas · {kg3(p.weightKg)}
        </div>
        <div>
          <small>
            {p.lots.map((l) => `${l.batchName || l.sizerBatchId}: ${count(l.fruitCount)} frutas, ${kg3(l.weightKg)}`).join(" · ")}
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
export default function SizerEvents({ refreshKey, active }: { refreshKey: unknown; active: boolean }) {
  const [type, setType] = useState("");
  const [events, setEvents] = useState<SizerEventView[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [tick, setTick] = useState(0);
  // Solo cuenta la respuesta de la consulta más reciente.
  const latest = useRef(0);
  const shownType = useRef(type);

  useEffect(() => {
    if (!active) return;
    const timer = window.setInterval(() => {
      if (document.visibilityState === "visible") setTick((t) => t + 1);
    }, POLL_MS);
    return () => window.clearInterval(timer);
  }, [active]);

  useEffect(() => {
    // Con la vista cerrada no se consulta; al abrirla se pide lo último.
    if (!active) return;
    const id = ++latest.current;
    // Solo el cambio de filtro lo pide la persona; el reloj y los avisos no cuentan como uso de la sesión.
    const background = shownType.current === type;
    shownType.current = type;
    getSizerEvents(type, background)
      .then((result) => {
        if (id !== latest.current) return;
        setEvents(result);
        setError(null);
      })
      .catch((e: unknown) => {
        if (id === latest.current) setError(e instanceof Error ? e.message : "No se pudo consultar STR");
      });
  }, [type, refreshKey, tick, active]);

  return (
    <section className="panel sizer-events">
      <h2>Eventos del Sizer</h2>
      <div className="row">
        <select id="sizer-event-type" aria-label="Tipo de evento" value={type} onChange={(e) => setType(e.target.value)}>
          {TYPES.map((t) => (
            <option key={t.value} value={t.value}>{t.label}</option>
          ))}
        </select>
        <small>Los últimos 50, tal como llegaron. Se actualiza cada 5 s; se lee de STR, no del Sizer.</small>
      </div>

      {error && <p className="msg bad">{error}</p>}

      <Table
        rows={events ?? []}
        rowKey={(e) => e.id}
        columns={[
          { head: "Llegó", cell: (e) => when(e.receivedAt) },
          { head: "Evento", className: "event", cell: (e) => <>{e.eventType}{e.sizerEventId !== null && <small> #{e.sizerEventId}</small>}</> },
          {
            head: "Resumen",
            className: "summary",
            long: true,
            cell: (e) => (
              <>
                <Summary e={e} />
                <details>
                  <summary>JSON</summary>
                  <pre>{pretty(e.payload)}</pre>
                </details>
              </>
            ),
          },
          {
            head: "Estado",
            cell: (e) => (
              <>
                <span className={`pill ${STATE[e.state].cls}`}>{STATE[e.state].label}</span>
                {e.attempts > 0 && <small> {e.attempts} intentos</small>}
                {e.lastError && <div className="wrap"><small>{e.lastError}</small></div>}
              </>
            ),
          },
        ]}
      />
      {events?.length === 0 && <p className="hint">Todavía no ha llegado nada del Sizer.</p>}
    </section>
  );
}
