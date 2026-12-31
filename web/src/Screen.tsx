import { useEffect, useState } from "react";
import { getHealth, type HealthOnly, type HealthState, type Me } from "./api";
import { HEALTH_LABEL, when } from "./format";
import LineMonitor from "./LineMonitor";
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
    // A todo lo ancho y al menos del alto de la pantalla: el monitor no tiene por qué dejar márgenes vacíos.
    <div className="flex min-h-dvh flex-col">
      <header className="top">
        <div className="top-row max-w-none">
          <h1>
            STR <span>{device.name}</span>
          </h1>
          <button className="link screen-leave" onClick={leave}>
            Salir
          </button>
        </div>
        {views.length > 1 && (
          <nav className="tabs max-w-none" aria-label="Vistas">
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
      <main className="w-full max-w-none flex-1 pb-4">
        {views.includes("operacion") && (
          <div className="view flex-1" hidden={view !== "operacion"}>
            <ScreenOperation />
          </div>
        )}
        {views.includes("salud") && (
          <div className="view" hidden={view !== "salud"}>
            <ScreenHealth />
          </div>
        )}
      </main>
    </div>
  );
}

/** Lo que pasa en la línea, para leerlo de lejos (LineMonitor). */
function ScreenOperation() {
  const { status, data, error, warning, warningAt, clearWarning } = useOverview();
  return (
    <LineMonitor data={data} status={status} error={error} warning={warning} warningAt={warningAt} onCloseWarning={clearWarning} />
  );
}

/** Junto al color, para leer el estado de lejos y sin depender de distinguir el verde del rojo. */
const HEALTH_SYMBOL: Record<HealthState, string> = { Ok: "✓", Warn: "!", Bad: "✕", Off: "–" };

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
      <h2 className="2xl:text-2xl">Salud de las conexiones</h2>
      {error && <p className="msg bad 2xl:text-2xl">STR no contesta: {error}</p>}
      {!health && !error && <p className="hint">Cargando…</p>}
      {health && (
        <>
          <ul className="health-list 2xl:grid-cols-4 2xl:gap-5">
            {health.components.map((c) => {
              const s = HEALTH_LABEL[c.state];
              return (
                <li key={c.key} className={`health-item 2xl:p-7 2xl:text-3xl ${s.cls}`}>
                  <div className="health-head">
                    <b>{c.name}</b>
                    <span className={`pill 2xl:px-4 2xl:text-2xl ${s.cls}`}>
                      {HEALTH_SYMBOL[c.state]} {s.label}
                    </span>
                  </div>
                </li>
              );
            })}
          </ul>
          <small className="muted 2xl:text-lg">Revisado {when(health.checkedAt)}</small>
        </>
      )}
    </section>
  );
}
