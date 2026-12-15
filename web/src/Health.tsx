import { useState } from "react";
import { forgetPlcStation, type PlcHeartbeat, type SystemStatus } from "./api";
import { HEALTH_LABEL, duration, fullDate, when } from "./format";

/** Verde, amarillo, rojo o gris por componente. Todo sale de STR: ver la salud no le pega al Sizer. */
export function HealthPanel({
  status,
  error,
  onChanged,
}: {
  status: SystemStatus | null;
  error: string | null;
  onChanged: () => void;
}) {
  return (
    <section className="panel health">
      <h2>Salud de las conexiones</h2>
      {error && <p className="msg bad">No se pudo consultar el estado: {error}</p>}
      {!status && !error && <p className="hint">Cargando…</p>}
      {status && (
        <>
          <ul className="health-list">
            {status.components.map((c) => {
              const s = HEALTH_LABEL[c.state];
              return (
                <li key={c.key} className={`health-item ${s.cls}`}>
                  <div className="health-head">
                    <b>{c.name}</b>
                    <span className={`pill ${s.cls}`}>{s.label}</span>
                  </div>
                  <p className="wrap">{c.message}</p>
                  {c.lastActivityAt && (
                    <small>
                      {c.key === "str" ? "Desde" : "Último"}: {when(c.lastActivityAt)}
                    </small>
                  )}
                  {c.key === "plc" && status.plcHeartbeats.length > 0 && (
                    <PlcStations beats={status.plcHeartbeats} onChanged={onChanged} />
                  )}
                </li>
              );
            })}
          </ul>
          <p className="hint">
            El PLC tiene comunicación mientras llegue su latido. Si todavía no lo manda, solo se sabe cuándo llegó su último
            evento, y una línea parada y un PLC sin comunicación se ven igual. Una estación de prueba o una que ya no se
            usa se quita con «Quitar»; si vuelve a mandar latido, aparece otra vez. Revisado a las{" "}
            {when(status.checkedAt)}.
          </p>
        </>
      )}
    </section>
  );
}

/**
 * El último latido de cada estación, con «Quitar» para dejar de vigilar una de prueba o una que ya no se usa: si no,
 * deja al PLC en rojo hasta reiniciar STR. Pide confirmación en la misma fila, porque quitar una estación real apaga
 * su aviso hasta su siguiente latido.
 */
function PlcStations({ beats, onChanged }: { beats: PlcHeartbeat[]; onChanged: () => void }) {
  const [asking, setAsking] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function forget(station: string) {
    setBusy(true);
    setError(null);
    try {
      await forgetPlcStation(station);
      setAsking(null);
      onChanged();
    } catch (e) {
      setError(e instanceof Error ? e.message : "No se pudo quitar la estación");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="stations">
      <small>Último latido por estación:</small>
      <ul>
        {beats.map((h) =>
          asking === h.station ? (
            <li key={h.station} className="asking">
              <span className="wrap">
                ¿Quitar <b>{h.station}</b>? Deja de vigilarse hasta que mande otro latido.
              </span>
              <span className="actions">
                <button type="button" onClick={() => void forget(h.station)} disabled={busy}>
                  Sí, quitar
                </button>
                <button type="button" className="secondary" onClick={() => setAsking(null)} disabled={busy}>
                  Cancelar
                </button>
              </span>
            </li>
          ) : (
            <li key={h.station}>
              <span className="wrap">
                <b>{h.station}</b> {when(h.receivedAt)}
              </span>
              <button
                type="button"
                className="secondary"
                onClick={() => {
                  setAsking(h.station);
                  setError(null);
                }}
                disabled={busy}
              >
                Quitar
              </button>
            </li>
          ),
        )}
      </ul>
      {error && <p className="msg bad">{error}</p>}
    </div>
  );
}

/** Los huecos en que STR no estuvo corriendo: lo que mandó el PLC en ellos pudo no llegar. */
export function DowntimePanel({ status }: { status: SystemStatus }) {
  return (
    <section className="panel">
      <h2>
        Cuándo no estuvo corriendo STR <small>últimos 30 días</small>
      </h2>
      <p className="hint">
        Corriendo desde el {fullDate(status.run.startedAt)}. Lo que mandó el PLC mientras STR no corría pudo no llegar:
        depende de si el PLC guarda y reenvía lo que no pudo entregar (pregunta abierta M4). Los eventos del Sizer se
        recuperan al volver solo si la suscripción está encendida, y no si el Sizer reinició su numeración mientras tanto
        (docs/integraciones/sizer.md).
      </p>
      {status.downtime === null ? (
        <p className="hint">No se pudo consultar: la base no responde. Los huecos se ven en cuanto vuelva.</p>
      ) : status.downtime.length === 0 ? (
        <p className="hint">Sin huecos registrados.</p>
      ) : (
        <div className="table-wrap">
          <table>
            <thead><tr><th>Desde</th><th>Hasta</th><th>Duración</th><th>Cómo</th></tr></thead>
            <tbody>
              {status.downtime.map((d) => (
                <tr key={d.from}>
                  <td>{fullDate(d.from)}</td>
                  <td>{fullDate(d.to)}</td>
                  <td>{duration(d.from, d.to)}</td>
                  <td>
                    {d.clean ? (
                      "se detuvo"
                    ) : (
                      <span title="Se cayó sin detenerse: «Desde» es su último latido, pudo seguir hasta un minuto más.">
                        se cayó (aprox.)
                      </span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

/** La configuración con la que corre STR, de solo lectura y sin secretos. */
export function ConfigPanel({ status }: { status: SystemStatus }) {
  return (
    <section className="panel config">
      <details>
        <summary>
          <h2>Configuración</h2> <small>solo lectura · versión {status.run.version}</small>
        </summary>
        <p className="hint">
          En planta se cambia en <code>/etc/str/str.env</code>, con «__» en lugar de «:» en la clave (por ejemplo{" "}
          <code>Sizer__BaseUrl</code>), y se reinicia el servicio.
        </p>
        <div className="config-grid">
          {status.config.map((section) => (
            <div key={section.title}>
              <h3>{section.title}</h3>
              <dl>
                {section.items.map((item) => (
                  <div key={item.key + item.label}>
                    <dt>
                      {item.label}
                      {item.key && <code>{item.key}</code>}
                    </dt>
                    <dd className="wrap">{item.value}</dd>
                  </div>
                ))}
              </dl>
            </div>
          ))}
        </div>
      </details>
    </section>
  );
}
