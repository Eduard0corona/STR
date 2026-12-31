import { useCallback, useEffect, useMemo, useState } from "react";
import type { Me } from "./api";
import Appearance from "./Appearance";
import AuditLog from "./AuditLog";
import ChangePassword from "./ChangePassword";
import Login from "./Login";
import Operation from "./Operation";
import Screen from "./Screen";
import Simulator from "./Simulator";
import Summary from "./Summary";
import Technical from "./Technical";
import Trace, { type TraceKind, type TraceRequest } from "./Trace";
import { useOverview } from "./useOverview";
import { useStatus } from "./useStatus";
import { useSession, type Session } from "./session";
import UserMenu from "./UserMenu";
import Users from "./Users";
import Devices from "./Devices";
import { VIEWS, canSee, useView, type View } from "./useView";

/** Sin sesión, el inicio de sesión; con la contraseña temporal, cambiarla; si no, el dashboard. */
export default function App() {
  const session = useSession();
  if (session.loading) return <p className="hint auth">Cargando…</p>;
  if (!session.me) return <Login session={session} />;
  // Una pantalla registrada de la planta: sus vistas y nada más (ADR 0024).
  if (session.me.device) return <Screen key={session.me.device.id} me={session.me} session={session} />;
  if (session.me.mustChangePassword)
    return (
      <main className="auth">
        <ChangePassword forced onDone={() => void session.refresh()} />
        <button className="link" onClick={() => void session.logout()}>
          Salir
        </button>
      </main>
    );
  // La key rehace el dashboard si cambia el usuario: no queda nada de la sesión anterior en pantalla.
  return <Dashboard key={session.me.userName} me={session.me} session={session} />;
}

function Dashboard({ me, session }: { me: Me; session: Session }) {
  // El Simulador, además del rol, pide el interruptor encendido en el servidor (Simulator:Enabled).
  const allowed = useMemo(
    () =>
      VIEWS.filter((v) => canSee(me.roles, v.id) && (v.id !== "simulador" || me.simulatorEnabled)).map((v) => v.id),
    [me.roles, me.simulatorEnabled],
  );
  const { status, data, error, warning, refresh, refreshBackground, clearWarning } = useOverview();
  const { view, go } = useView(allowed);
  // Lo último que se supo puede ser viejo: con esto el Resumen no dice «Nada en revisión» sin saberlo (como el ADR 0029).
  const stale = error !== null || status === "reconectando" || status === "desconectado";
  const technical = allowed.includes("tecnico");
  const traceable = allowed.includes("trazabilidad");
  // El mismo rol que pide POST /api/lots (Policies.RegisterLots).
  const registersLots = me.roles.includes("Supervisor");
  // Se vuelve a pedir con cada cambio del overview y, por su cuenta, cada 15 s (ver useStatus). Solo quien ve Técnico.
  const { status: systemStatus, error: statusError, refresh: refreshStatus } = useStatus(data, technical);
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

  // Si la vista Técnico ve que la base ya responde, el overview con error se pide en seguida, sin esperar el reintento
  // de 15 s de useOverview.
  useEffect(() => {
    // Lo pide el sondeo de 15 s, no la persona: no cuenta como uso de la sesión.
    if (error && systemStatus && !databaseDown) refreshBackground();
  }, [systemStatus, error, databaseDown, refreshBackground]);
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
          <UserMenu session={session} />
        </div>
        <nav className="tabs" aria-label="Vistas">
          {VIEWS.filter((v) => allowed.includes(v.id)).map((v) => (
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
        {allowed.includes("resumen") && (
          <div className="view" hidden={view !== "resumen"}>
            <Summary active={view === "resumen"} pendingReview={stale ? null : (data?.pendingReview.total ?? null)} openTrace={openTrace} />
          </div>
        )}
        <div className="view" hidden={view !== "operacion"}>
          {data ? (
            <Operation
              data={data}
              openTrace={traceable ? openTrace : undefined}
              onLotRegistered={registersLots ? refreshBackground : undefined}
              seesTechnical={technical}
            />
          ) : (
            !error && <p className="hint">Cargando…</p>
          )}
        </div>
        {traceable && (
          <div className="view" hidden={view !== "trazabilidad"}>
            <Trace request={traceRequest} />
          </div>
        )}
        {technical && (
          <div className="view" hidden={view !== "tecnico"}>
            <Technical
              data={data}
              active={view === "tecnico"}
              status={systemStatus}
              statusError={statusError}
              refreshStatus={refreshStatus}
            />
          </div>
        )}
        {allowed.includes("simulador") && (
          <div className="view" hidden={view !== "simulador"}>
            <Simulator onDone={() => void refresh()} />
          </div>
        )}
        {allowed.includes("usuarios") && (
          <div className="view" hidden={view !== "usuarios"}>
            <Users me={me.userName} />
            <Devices onRegistered={() => void session.refresh()} />
          </div>
        )}
        {allowed.includes("bitacora") && (
          <div className="view" hidden={view !== "bitacora"}>
            <AuditLog active={view === "bitacora"} />
          </div>
        )}
        {allowed.includes("apariencia") && (
          <div className="view" hidden={view !== "apariencia"}>
            <Appearance active={view === "apariencia"} />
          </div>
        )}
      </main>
    </>
  );
}
