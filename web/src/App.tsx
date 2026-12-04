import { useCallback, useState } from "react";
import Operation from "./Operation";
import Simulator from "./Simulator";
import Technical from "./Technical";
import Trace, { type TraceKind, type TraceRequest } from "./Trace";
import { useOverview } from "./useOverview";
import { VIEWS, useView, type View } from "./useView";

export default function App() {
  const { status, data, error, warning, refresh, clearWarning } = useOverview();
  const { view, go } = useView();
  const [traceRequest, setTraceRequest] = useState<TraceRequest | null>(null);

  const openTrace = useCallback(
    (kind: TraceKind, code: string) => {
      setTraceRequest((r) => ({ kind, code, seq: (r?.seq ?? 0) + 1 }));
      go("trazabilidad");
    },
    [go],
  );

  // Las insignias de las pestañas avisan de lo que hay que atender aunque se esté en otra vista.
  const badge: Partial<Record<View, { text: string; cls: string }>> = {};
  if (data && data.pendingReview.total > 0) badge.operacion = { text: String(data.pendingReview.total), cls: "warn" };
  if (data && data.inboxFailed.length > 0)
    badge.tecnico = { text: data.inboxFailed.length >= 10 ? "10+" : String(data.inboxFailed.length), cls: "bad" };

  return (
    <>
      <header className="top">
        <div className="top-row">
          <h1>
            STR <span>Trazabilidad</span>
          </h1>
          <span className={`pill conn-${status}`}>Tiempo real: {status}</span>
          {data && data.inboxPending > 0 && <span className="pill warn">{data.inboxPending} eventos en cola</span>}
        </div>
        <nav className="tabs" aria-label="Vistas">
          {VIEWS.map((v) => (
            <a key={v.id} href={`#/${v.id}`} aria-current={view === v.id ? "page" : undefined}>
              {v.label}
              {badge[v.id] && <span className={`badge ${badge[v.id]!.cls}`}>{badge[v.id]!.text}</span>}
            </a>
          ))}
        </nav>
      </header>

      <main>
        {error && <p className="msg bad">{error}. Revisa que la API de STR esté corriendo.</p>}
        {warning && (
          <p className="msg bad" role="alert">
            {warning} <button className="link" onClick={clearWarning}>Cerrar</button>
          </p>
        )}

        {/* Las vistas se quedan montadas: al cambiar de pestaña no se pierde una búsqueda ni lo escrito en el simulador. */}
        <div className="view" hidden={view !== "operacion"}>
          {data ? <Operation data={data} refresh={refresh} openTrace={openTrace} /> : !error && <p className="hint">Cargando…</p>}
        </div>
        <div className="view" hidden={view !== "trazabilidad"}>
          <Trace request={traceRequest} />
        </div>
        <div className="view" hidden={view !== "tecnico"}>
          {data ? <Technical data={data} active={view === "tecnico"} /> : !error && <p className="hint">Cargando…</p>}
        </div>
        <div className="view" hidden={view !== "simulador"}>
          <Simulator onDone={() => void refresh()} />
        </div>
      </main>
    </>
  );
}
