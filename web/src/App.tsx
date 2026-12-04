import Simulator from "./Simulator";
import SizerEvents from "./SizerEvents";
import Trace from "./Trace";
import { rejectBin, releaseBin, type InboundBin, type Lot } from "./api";
import { useOverview } from "./useOverview";

const time = (iso: string | null) => (iso ? new Date(iso).toLocaleTimeString() : "");
const kg = (n: number | null) => (n === null ? "sin peso" : `${n.toFixed(1)} kg`);

const LOT_LABEL: Record<Lot["status"], string> = { Pending: "Pendiente", Active: "Activo", Closed: "Cerrado" };
const BIN_LABEL: Record<InboundBin["status"], string> = {
  Validated: "Validado",
  PendingReview: "En revisión",
  Released: "Liberado",
  Rejected: "Rechazado",
};

export default function App() {
  const { status, data, error, warning, refresh, clearWarning } = useOverview();

  async function review(action: (id: number) => Promise<string>, id: number) {
    try {
      await action(id);
    } catch (e) {
      window.console.error(e);
    }
    void refresh();
  }

  return (
    <main>
      <header>
        <h1>STR · Trazabilidad</h1>
        <span className={`pill conn-${status}`}>Tiempo real: {status}</span>
        {data && data.inboxPending > 0 && <span className="pill warn">{data.inboxPending} eventos en cola</span>}
      </header>

      {error && <p className="msg bad">{error}. Revisa que la API de STR esté corriendo en el puerto 5080.</p>}
      {warning && (
        <p className="msg bad">
          {warning} <button className="link" onClick={clearWarning}>Cerrar</button>
        </p>
      )}

      <Simulator onDone={() => void refresh()} />

      <Trace />

      {data && data.inboxFailed.length > 0 && (
        <section className="panel">
          <h2>Eventos que no se pudieron procesar</h2>
          <table>
            <thead><tr><th>Origen</th><th>Tipo</th><th>Intentos</th><th>Error</th></tr></thead>
            <tbody>
              {data.inboxFailed.map((m) => (
                <tr key={m.id}><td>{m.source}</td><td>{m.eventType}</td><td>{m.attempts}</td><td>{m.lastError}</td></tr>
              ))}
            </tbody>
          </table>
        </section>
      )}

      <div className="grid">
        <section className="panel">
          <h2>Lotes</h2>
          <table>
            <thead><tr><th>Código</th><th>Estado</th><th>Lote en Sizer</th><th>Activado</th></tr></thead>
            <tbody>
              {data?.lots.map((l) => (
                <tr key={l.id}>
                  <td>{l.code}</td>
                  <td><span className={`pill lot-${l.status}`}>{LOT_LABEL[l.status]}</span></td>
                  <td>{l.sizerBatchId ?? "no enviado"}</td>
                  <td>{time(l.activatedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data?.lots.length === 0 && <p className="hint">Sin lotes. Registra uno en el paso 0.</p>}
        </section>

        <section className="panel">
          <h2>Bins de entrada</h2>
          <table>
            <thead><tr><th>Lote leído</th><th>Estado</th><th>Peso neto</th><th>Hora</th><th></th></tr></thead>
            <tbody>
              {data?.inboundBins.map((b) => (
                <tr key={b.id}>
                  <td>{b.lotCode || "(vacío)"}</td>
                  <td>
                    <span className={`pill bin-${b.status}`}>{BIN_LABEL[b.status]}</span>
                    {b.reviewReason && b.status === "PendingReview" && <small> {b.reviewReason}</small>}
                  </td>
                  <td>{kg(b.netWeightKg)}</td>
                  <td>{time(b.readAt)}</td>
                  <td>
                    {b.status === "PendingReview" && (
                      <span className="row">
                        <button onClick={() => void review(releaseBin, b.id)}>Liberar</button>
                        <button className="secondary" onClick={() => void review(rejectBin, b.id)}>Rechazar</button>
                      </span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          {data?.inboundBins.length === 0 && <p className="hint">Sin lecturas todavía.</p>}
        </section>

        <section className="panel">
          <h2>Packs del Sizer</h2>
          <table>
            <thead><tr><th>Salida</th><th>Lotes</th><th>Frutas</th><th>Peso Sizer</th><th>Bin</th></tr></thead>
            <tbody>
              {data?.packs.map((p) => (
                <tr key={p.id}>
                  <td>{p.outletName || p.outletId}</td>
                  <td>{p.lots.map((l) => l.batchName || l.sizerBatchId).join(", ")}</td>
                  <td>{p.fruitCount}</td>
                  <td>{kg(p.sizerWeightKg)}</td>
                  <td>{p.binCode ?? <span className="pill warn">esperando bin</span>}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data?.packs.length === 0 && <p className="hint">Sin packs todavía.</p>}
        </section>

        <section className="panel">
          <h2>Bins de salida</h2>
          <table>
            <thead><tr><th>Código</th><th>Salida</th><th>Peso neto</th><th>Pack</th><th>ERP</th></tr></thead>
            <tbody>
              {data?.outboundBins.map((b) => (
                <tr key={b.id}>
                  <td>{b.binCode}</td>
                  <td>{b.outletId}</td>
                  <td>{kg(b.netWeightKg)}</td>
                  <td>{b.packId ?? <span className="pill warn">esperando pack</span>}</td>
                  <td>{b.erpQueuedAt ? <span className="pill ok">encolado</span> : "pendiente"}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data?.outboundBins.length === 0 && <p className="hint">Sin bins de salida todavía.</p>}
        </section>
      </div>

      {/* Se refresca con cada aviso de SignalR y, por su cuenta, cada 5 s (ver SizerEvents). */}
      <SizerEvents refreshKey={data} />

      <section className="panel">
        <h2>Envíos al ERP</h2>
        <table>
          <thead><tr><th>Destino</th><th>Estado</th><th>Intentos</th><th>Clave de idempotencia</th><th>Contenido</th></tr></thead>
          <tbody>
            {data?.outbox.map((m) => (
              <tr key={m.id}>
                <td>{m.destination}</td>
                <td>
                  {m.processedAt ? <span className="pill ok">enviado {time(m.processedAt)}</span> : <span className="pill warn">en cola</span>}
                  {m.lastError && <small> {m.lastError}</small>}
                </td>
                <td>{m.attempts}</td>
                <td><code>{m.idempotencyKey}</code></td>
                <td><code className="payload">{m.payload}</code></td>
              </tr>
            ))}
          </tbody>
        </table>
        {data?.outbox.length === 0 && <p className="hint">Nada enviado todavía.</p>}
      </section>
    </main>
  );
}
