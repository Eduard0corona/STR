import { useCallback, useEffect, useState } from "react";
import Operation from "./Operation";
import Simulator from "./Simulator";
import Technical from "./Technical";
import Trace, { type TraceKind, type TraceRequest } from "./Trace";
import { useOverview } from "./useOverview";
import { useStatus } from "./useStatus";
import { VIEWS, useView, type View } from "./useView";

export default function App() {
  const { status, data, error, warning, refresh, clearWarning } = useOverview();
  const { view, go } = useView();
  // Se vuelve a pedir con cada cambio del overview y, por su cuenta, cada 15 s (ver useStatus).
  const { status: systemStatus, error: statusError, refresh: refreshStatus } = useStatus(data);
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
  // Técnico: rojo si algún componente falla, amarillo si alguno pide atención. Sin estado todavía, los eventos fallidos.
  const databaseDown = systemStatus?.components.some((c) => c.key === "database" && c.state === "Bad") ?? false;

  // El overview solo se vuelve a pedir con un aviso de SignalR, y si la base cayó y volvió con la línea parada no llega
  // ninguno. Cuando el estado dice que la base responde y el overview sigue con error, se pide otra vez.
  useEffect(() => {
    if (error && systemStatus && !databaseDown) void refresh();
  }, [systemStatus, error, databaseDown, refresh]);
  const bad = systemStatus?.components.filter((c) => c.state === "Bad").length ?? 0;
  const warn = systemStatus?.components.filter((c) => c.state === "Warn").length ?? 0;
  if (statusError) badge.tecnico = { text: "!", cls: "bad" };
  else if (bad > 0) badge.tecnico = { text: String(bad), cls: "bad" };
  else if (warn > 0) badge.tecnico = { text: String(warn), cls: "warn" };
  else if (!systemStatus && data && data.inboxFailed.length > 0)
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
        {error && (
          <p className="msg bad">
            {databaseDown
              ? "La base de datos de STR no responde. El detalle está en la vista Técnico."
              : `${error}. Revisa que la API de STR esté corriendo.`}
          </p>
        )}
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
          <Technical
            data={data}
            active={view === "tecnico"}
            status={systemStatus}
            statusError={statusError}
            refreshStatus={refreshStatus}
          />
        </div>
        <div className="view" hidden={view !== "simulador"}>
          <Simulator onDone={() => void refresh()} />
        </div>
      </main>
    </>
  );
}
