import { useState } from "react";
import { rejectBin, releaseBin, type Overview, type PendingReview } from "./api";
import { BIN_LABEL, ERP_LABEL, LOT_LABEL, count, kg, when } from "./format";
import StationId from "./StationId";
import type { TraceKind } from "./Trace";

type PendingBin = PendingReview["bins"][number];

type Props = {
  data: Overview;
  refresh: () => Promise<void>;
  /** Sin él, los códigos se muestran sin enlace: el rol no ve Trazabilidad. */
  openTrace?: (kind: TraceKind, code: string) => void;
  /** Operador o Supervisor: los demás roles ven los bins en revisión pero no los atienden. */
  canReview: boolean;
};

/** Un código que lleva a su trazabilidad. Vacío, no hay nada que buscar. */
function TraceLink({ kind, code, openTrace }: { kind: TraceKind; code: string; openTrace: Props["openTrace"] }) {
  if (!code) return <>(vacío)</>;
  if (!openTrace) return <>{code}</>;
  return (
    <button className="link" title={kind === "lot" ? "Ver la trazabilidad del lote" : "Ver la trazabilidad del bin"} onClick={() => openTrace(kind, code)}>
      {code}
    </button>
  );
}

type Action = "release" | "reject";

const DONE: Record<Action, { label: string; cls: string }> = {
  release: { label: "Liberado", cls: "ok" },
  reject: { label: "Rechazado", cls: "bad" },
};

function ReviewCard({ bin, onDone, canReview }: { bin: PendingBin; onDone: () => void; canReview: boolean }) {
  const [busy, setBusy] = useState<Action | null>(null);
  const [done, setDone] = useState<Action | null>(null);
  const [error, setError] = useState<string | null>(null);
  const locked = busy !== null || done !== null;

  async function act(kind: Action, action: (id: number) => Promise<string>) {
    setBusy(kind);
    setError(null);
    try {
      await action(bin.id);
      // La tarjeta sigue en pantalla hasta que llega el overview nuevo, que puede tardar o fallar. Queda bloqueada y
      // dice qué se guardó: un segundo toque mostraría en rojo un error de algo que sí quedó.
      setDone(kind);
      onDone();
    } catch (e) {
      // Antes el error solo iba a la consola y el operador no sabía que el bin seguía en revisión.
      setError(e instanceof Error ? e.message : "No se pudo guardar. Intenta de nuevo.");
      // El error puede ser que otra pantalla ya lo atendió: con el overview nuevo, si el bin sigue en revisión la
      // tarjeta se queda con su mensaje, y si no, desaparece.
      onDone();
    } finally {
      setBusy(null);
    }
  }

  return (
    <article className="review-card" aria-label={`Bin en revisión ${bin.lotCode}`}>
      <div className="review-head">
        {done ? <span className={`pill ${DONE[done].cls}`}>{DONE[done].label}</span> : <span className="pill warn">{BIN_LABEL[bin.status]}</span>}
        <small>
          <StationId station={bin.station} requestId={bin.requestId} /> · {when(bin.readAt)}
        </small>
      </div>
      <p className="review-code">{bin.lotCode || "(sin código)"}</p>
      <p className="review-reason">
        {bin.reviewReason ?? "Sin motivo registrado"} · {kg(bin.netWeightKg)}
      </p>
      {canReview && (
      <div className="review-actions">
        <button disabled={locked} onClick={() => void act("release", releaseBin)}>
          {busy === "release" ? "Liberando…" : "Liberar"}
        </button>
        <button className="secondary" disabled={locked} onClick={() => void act("reject", rejectBin)}>
          {busy === "reject" ? "Rechazando…" : "Rechazar"}
        </button>
      </div>
      )}
      {done && (
        <p className="msg ok" role="status">
          Guardado. Se quita de la lista en cuanto se actualice.
        </p>
      )}
      {error && (
        <p className="msg bad" role="alert">
          {error}
        </p>
      )}
    </article>
  );
}

/** Lo que el operador necesita ver y atender en la línea. */
export default function Operation({ data, refresh, openTrace, canReview }: Props) {
  const active = data.activeLots;
  const pending = data.pendingReview;

  return (
    <>
      <div className="stats">
        <div className="stat">
          <small>Lote activo</small>
          <b>
            {active.length === 0
              ? "ninguno"
              : active.map((l, i) => (
                  <span key={l.id}>
                    {i > 0 && ", "}
                    <TraceLink kind="lot" code={l.code} openTrace={openTrace} />
                  </span>
                ))}
          </b>
        </div>
        <div className={`stat ${pending.total > 0 ? "warn" : ""}`}>
          <small>Bins por revisar</small>
          <b>{count(pending.total)}</b>
        </div>
        <div className={`stat ${data.inboxPending > 0 ? "warn" : ""}`}>
          <small>Eventos en cola</small>
          <b>{count(data.inboxPending)}</b>
        </div>
      </div>

      {data.inboxFailed.length > 0 && (
        <p className="msg bad">
          Hay eventos que no se pudieron procesar. <a href="#/tecnico">Ver en Técnico</a>
        </p>
      )}

      <section className="panel attend">
        <h2>Por atender</h2>
        {pending.total === 0 ? (
          <p className="hint">Nada por atender: no hay bins en revisión.</p>
        ) : (
          <>
            <p className="hint">
              Bins cuyo lote no se pudo validar. Revisa el bin y libéralo o recházalo; los más viejos van primero.
            </p>
            <div className="review-grid">
              {pending.bins.map((b) => (
                <ReviewCard key={b.id} bin={b} canReview={canReview} onDone={() => void refresh()} />
              ))}
            </div>
            {pending.total > pending.bins.length && (
              <p className="hint">
                Se muestran los {count(pending.bins.length)} más viejos de {count(pending.total)}.
              </p>
            )}
          </>
        )}
      </section>

      <h2 className="section-title">Actividad reciente</h2>
      <div className="grid">
        <section className="panel">
          <h2>
            Bins de entrada <small>últimos 30</small>
          </h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Lote leído</th><th>Estado</th><th>Peso neto</th><th>Hora</th><th>Estación e id</th></tr></thead>
              <tbody>
                {data.inboundBins.map((b) => (
                  <tr key={b.id}>
                    <td><TraceLink kind="lot" code={b.lotCode} openTrace={openTrace} /></td>
                    <td><span className={`pill bin-${b.status}`}>{BIN_LABEL[b.status]}</span></td>
                    <td>{kg(b.netWeightKg)}</td>
                    <td>{when(b.readAt)}</td>
                    <td className="wrap"><StationId station={b.station} requestId={b.requestId} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {data.inboundBins.length === 0 && <p className="hint">Sin lecturas todavía.</p>}
        </section>

        <section className="panel">
          <h2>
            Packs del Sizer <small>últimos 30</small>
          </h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Salida</th><th>Lotes</th><th>Frutas</th><th>Peso Sizer</th><th>Bin</th></tr></thead>
              <tbody>
                {data.packs.map((p) => (
                  <tr key={p.id}>
                    <td>{p.outletName || p.outletId}</td>
                    <td>{p.lots.map((l) => l.batchName || l.sizerBatchId).join(", ")}</td>
                    <td>{count(p.fruitCount)}</td>
                    <td>{kg(p.sizerWeightKg)}</td>
                    <td>{p.binCode ? <TraceLink kind="bin" code={p.binCode} openTrace={openTrace} /> : <span className="pill warn">esperando bin</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {data.packs.length === 0 && <p className="hint">Sin packs todavía.</p>}
        </section>

        <section className="panel">
          <h2>
            Bins de salida <small>últimos 30</small>
          </h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Código</th><th>Salida</th><th>Peso neto</th><th>Hora</th><th>ERP</th></tr></thead>
              <tbody>
                {data.outboundBins.map((b) => {
                  const erp = ERP_LABEL[b.erp.state];
                  return (
                    <tr key={b.id}>
                      <td><TraceLink kind="bin" code={b.binCode} openTrace={openTrace} /></td>
                      <td>{b.outletId}</td>
                      <td>{kg(b.netWeightKg)}</td>
                      <td>{when(b.readAt)}</td>
                      <td><span className={`pill ${erp.cls}`}>{erp.label}</span></td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
          {data.outboundBins.length === 0 && <p className="hint">Sin bins de salida todavía.</p>}
        </section>

        <section className="panel">
          <h2>
            Lotes <small>últimos 20</small>
          </h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Código</th><th>Estado</th><th>Lote en Sizer</th><th>Activado</th></tr></thead>
              <tbody>
                {data.lots.map((l) => (
                  <tr key={l.id}>
                    <td><TraceLink kind="lot" code={l.code} openTrace={openTrace} /></td>
                    <td><span className={`pill lot-${l.status}`}>{LOT_LABEL[l.status]}</span></td>
                    <td>{l.sizerBatchId ?? "no enviado"}</td>
                    <td>{when(l.activatedAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {data.lots.length === 0 && (
            <p className="hint">
              Sin lotes. Por ahora se registran en el <a href="#/simulador">Simulador</a>, paso 0.
            </p>
          )}
        </section>
      </div>
    </>
  );
}
