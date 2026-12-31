import { useEffect, useState } from "react";
import { getHealth, type HealthOnly, type Me } from "./api";
import { HEALTH_LABEL, when } from "./format";
import Operation from "./Operation";
import type { Session } from "./session";
import { refreshTheme } from "./theme";
import { useOverview } from "./useOverview";

const HEALTH_POLL_MS = 15000;

/**
 * Una pantalla registrada de la planta (ADR 0024): sus vistas, sin botones ni menú de usuario. Nadie inicia sesión en
 * ella; la sesión es de la pantalla y la revoca un administrador.
 */
export default function Screen({ me, session }: { me: Me; session: Session }) {
  const device = me.device!;
  const views = device.views;
  const [view, setView] = useState(views[0]);

  const leave = () => {
    if (window.confirm("Esta PC dejará de ser la pantalla y hará falta un administrador para volver a registrarla. ¿Salir?"))
      void session.logout();
  };

  return (
    <>
      <header className="top">
        <div className="top-row">
          <h1>
            STR <span>{device.name}</span>
          </h1>
          <button className="link screen-leave" onClick={leave}>
            Salir
          </button>
        </div>
        {views.length > 1 && (
          <nav className="tabs" aria-label="Vistas">
            {views.map((v) => (
              <a
                key={v}
                href={`#/${v}`}
                aria-current={view === v ? "page" : undefined}
                onClick={(e) => {
                  e.preventDefault();
                  setView(v);
                }}
              >
                {v === "operacion" ? "Operación" : "Salud"}
              </a>
            ))}
          </nav>
        )}
      </header>
      <main>
        {views.includes("operacion") && (
          <div className="view" hidden={view !== "operacion"}>
            <ScreenOperation />
          </div>
        )}
        {views.includes("salud") && (
          <div className="view" hidden={view !== "salud"}>
            <ScreenHealth />
          </div>
        )}
      </main>
    </>
  );
}

/** Operación tal cual, sin enlaces a Trazabilidad ni Registrar lote: una pantalla no tiene esos permisos. */
function ScreenOperation() {
  const { status, data, error, warning, clearWarning } = useOverview();
  return (
    <>
      <p className="screen-status">
        <span className={`pill conn-${status}`}>Tiempo real: {status}</span>
      </p>
      {error && <p className="msg bad">{error}. STR no contesta; se vuelve a intentar solo.</p>}
      {/* Lo que STR avisa a la línea, como un bin liberado sin lote registrado que hay que sacar: aquí es donde se ve. */}
      {warning && (
        <p className="msg bad" role="alert">
          {warning} <button className="link" onClick={clearWarning}>Cerrar</button>
        </p>
      )}
      {data ? <Operation data={data} /> : !error && <p className="hint">Cargando…</p>}
    </>
  );
}

/** El color de cada componente, sin configuración: lo mismo que el semáforo de Técnico, para un monitor. */
function ScreenHealth() {
  const [health, setHealth] = useState<HealthOnly | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    const load = () => {
      // Una pantalla que solo muestra la salud no tiene tiempo real: el tema de la planta lo pregunta aquí.
      void refreshTheme();
      return getHealth(true)
        .then((h) => {
          if (cancelled) return;
          setHealth(h);
          setError(null);
        })
        .catch((e: unknown) => {
          if (cancelled) return;
          // Sin respuesta no se deja el último estado bueno: con STR caído, todo saldría «bien».
          setHealth(null);
          setError(e instanceof Error ? e.message : "No se pudo consultar");
        });
    };
    void load();
    const timer = window.setInterval(() => void load(), HEALTH_POLL_MS);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, []);

  return (
    <section className="panel health">
      <h2>Salud de las conexiones</h2>
      {error && <p className="msg bad">STR no contesta: {error}</p>}
      {!health && !error && <p className="hint">Cargando…</p>}
      {health && (
        <>
          <ul className="health-list">
            {health.components.map((c) => {
              const s = HEALTH_LABEL[c.state];
              return (
                <li key={c.key} className={`health-item ${s.cls}`}>
                  <div className="health-head">
                    <b>{c.name}</b>
                    <span className={`pill ${s.cls}`}>{s.label}</span>
                  </div>
                </li>
              );
            })}
          </ul>
          <small className="muted">Revisado {when(health.checkedAt)}</small>
        </>
      )}
    </section>
  );
}
