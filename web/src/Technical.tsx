import type { Overview, SystemStatus } from "./api";
import { DiagnosticsPanel } from "./Diagnostics";
import { ConfigPanel, DowntimePanel, HealthPanel } from "./Health";
import { count, kg, pretty, when } from "./format";
import SizerEvents from "./SizerEvents";

type Props = {
  data: Overview | null;
  active: boolean;
  status: SystemStatus | null;
  statusError: string | null;
  refreshStatus: () => void;
};

/** Diagnóstico: lo que llegó, lo que falló y lo que se mandó al ERP, tal cual. */
export default function Technical({ data, active, status, statusError, refreshStatus }: Props) {
  return (
    <>
      <HealthPanel status={status} error={statusError} onChanged={refreshStatus} />
      <DiagnosticsPanel />

      {/* La salud no depende del overview: si la base no responde, el overview falla y la salud sigue ahí. */}
      {data && (
      <>
      <section className="panel">
        <h2>Eventos que no se pudieron procesar</h2>
        {data.inboxFailed.length === 0 ? (
          <p className="hint">Ninguno: lo que llegó ya se procesó o está en cola.</p>
        ) : (
          <>
            <p className="hint">
              Los 10 más recientes con al menos un intento fallido: los que siguen reintentando y los que se abandonaron.
            </p>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Origen</th><th>Tipo</th><th>Intentos</th><th>Error</th></tr></thead>
                <tbody>
                  {data.inboxFailed.map((m) => (
                    <tr key={m.id}><td>{m.source}</td><td>{m.eventType}</td><td>{m.attempts}</td><td className="wrap">{m.lastError}</td></tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </section>

      <section className="panel">
        <h2>
          Pesos sin lectura {data.unlinkedWeights.total > 0 && <small>{count(data.unlinkedWeights.total)} sin ligar</small>}
        </h2>
        {data.unlinkedWeights.total === 0 ? (
          <p className="hint">Ninguno: cada peso que llegó quedó en un bin.</p>
        ) : (
          <>
            <p className="hint">
              Pesos de recepción que no quedaron en ningún bin. Solo los que esperan su lectura («Su lectura todavía no
              llega») se ligan solos cuando llega y dejan esta lista. Los demás no se mueven: anota la hora y la estación y
              revísalos con la línea.
            </p>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Pesado</th><th>Estación</th><th>Peso</th><th>Lectura</th><th>Por qué</th></tr></thead>
                <tbody>
                  {data.unlinkedWeights.weights.map((w) => (
                    <tr key={w.id}>
                      <td>{when(w.weighedAt)}</td>
                      <td>{w.station}</td>
                      <td>{kg(w.netWeightKg)}</td>
                      <td>{w.readRequestId ?? "—"}</td>
                      <td className="wrap">{w.reason}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </section>

      <section className="panel">
        <h2>
          Decisiones del panel sin lectura{" "}
          {data.waitingDecisions.total > 0 && <small>{count(data.waitingDecisions.total)} esperando</small>}
        </h2>
        {data.waitingDecisions.total === 0 ? (
          <p className="hint">Ninguna: cada decisión del botón del panel encontró su lectura.</p>
        ) : (
          <>
            <p className="hint">
              El operador decidió con el botón del panel, pero la lectura de ese bin no ha llegado a STR. Normalmente llega
              en seguida, con el reenvío del CSV del PLC, y la decisión se aplica sola. Si una se queda aquí, esa lectura no
              llegó: revisa con la línea qué pasó con el bin.
            </p>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Decidida</th><th>Estación</th><th>Lectura</th><th>Decisión</th><th>Quién</th></tr></thead>
                <tbody>
                  {data.waitingDecisions.decisions.map((d) => (
                    <tr key={d.id}>
                      <td>{when(d.decidedAt)}</td>
                      <td>{d.station}</td>
                      <td>{d.readRequestId}</td>
                      <td>{d.released ? "Liberar" : "Rechazar"}</td>
                      <td>{d.operator ?? "panel del PLC"}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </section>

      <section className="panel">
        <h2>
          Liberadas a mano desde el CSV{" "}
          {data.csvReads.total > 0 && (
            <small>{count(data.csvReads.total)} en total · {count(data.csvReads.last30Days)} en 30 días</small>
          )}
        </h2>
        {data.csvReads.total === 0 ? (
          <p className="hint">Ninguna: no ha llegado del CSV del PLC ningún bin que el operador dejara pasar a mano.</p>
        ) : (
          <>
            <p className="hint">
              Bins que el operador validó a mano y dejó pasar mientras STR estaba caído, y que el PLC reenvió desde su CSV.
              STR los registra tal como llegaron, con el lote de su código aunque no estuviera registrado, y sin lote si
              fueron «No read». Sirve para ver si esto pasa seguido o muy de vez en cuando. Las 20 más recientes:
            </p>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Leída</th><th>Estación</th><th>Lectura</th><th>Lote</th><th>STR no la habría validado por</th></tr></thead>
                <tbody>
                  {data.csvReads.reads.map((r) => (
                    <tr key={r.id}>
                      <td>{when(r.readAt)}</td>
                      <td>{r.station}</td>
                      <td>{r.requestId ?? "—"}</td>
                      <td>{r.lotCode || "sin código"}</td>
                      <td className="wrap">{r.reason ?? "—"}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </section>

      <section className="panel">
        <h2>Decisiones del panel con motivo</h2>
        {data.notedDecisions.length === 0 ? (
          <p className="hint">Ninguna: STR aplicó cada decisión del botón del panel tal como llegó.</p>
        ) : (
          <>
            <p className="hint">
              Las 20 más recientes que STR no aplicó tal como llegaron. Un bin liberado sin lote registrado o sin código
              quedó rechazado: si sigue en la línea, hay que sacarlo a mano. Una decisión ignorada no cambió el bin.
            </p>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Decidida</th><th>Estación</th><th>Lectura</th><th>Decisión</th><th>Qué hizo STR</th></tr></thead>
                <tbody>
                  {data.notedDecisions.map((d) => (
                    <tr key={d.id}>
                      <td>{when(d.decidedAt)}</td>
                      <td>{d.station}</td>
                      <td>{d.readRequestId}</td>
                      <td>{d.released ? "Liberar" : "Rechazar"}</td>
                      <td className="wrap">{d.outcome === "Ignored" ? "Ignorada" : "Aplicada"}: {d.note}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </section>

      {/* Se refresca con cada aviso de SignalR y, mientras esta vista está abierta, cada 5 s (ver SizerEvents). */}
      <SizerEvents refreshKey={data} active={active} />

      <section className="panel">
        <h2>
          Envíos al ERP <small>últimos 20</small>
        </h2>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Creado</th><th>Destino</th><th>Estado</th><th>Intentos</th><th>Clave de idempotencia y contenido</th></tr></thead>
            <tbody>
              {data.outbox.map((m) => (
                <tr key={m.id}>
                  <td>{when(m.createdAt)}</td>
                  <td>{m.destination}</td>
                  <td>
                    {m.processedAt ? <span className="pill ok">enviado {when(m.processedAt)}</span> : <span className="pill warn">en cola</span>}
                    {m.lastError && <div><small className="wrap">{m.lastError}</small></div>}
                  </td>
                  <td>{m.attempts}</td>
                  <td className="payload-cell">
                    <code>{m.idempotencyKey}</code>
                    <details>
                      <summary>Contenido</summary>
                      <pre>{pretty(m.payload)}</pre>
                    </details>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        {data.outbox.length === 0 && <p className="hint">Nada enviado todavía.</p>}
      </section>
      </>
      )}

      {status && (
        <section className="panel">
          <h2>
            Requests del PLC rechazados <small>los 20 más recientes</small>
          </h2>
          {status.plcRejections === null ? (
            <p className="hint">No se pudo consultar: la base no responde. Mientras tanto, cada rechazo queda en el log de STR.</p>
          ) : status.plcRejections.length === 0 ? (
            <p className="hint">Ninguno.</p>
          ) : (
            <div className="table-wrap">
              <table>
                <thead><tr><th>Hora</th><th>Respuesta</th><th>Endpoint</th><th>Estación e id</th><th>Motivo</th></tr></thead>
                <tbody>
                  {status.plcRejections.map((r, i) => (
                    <tr key={`${r.at}-${i}`}>
                      <td>{when(r.at)}</td>
                      <td>{r.statusCode}</td>
                      <td className="wrap"><code>{r.endpoint}</code></td>
                      <td className="wrap">{[r.station, r.requestId].filter(Boolean).join(" · ") || "—"}</td>
                      <td className="wrap">{r.reason}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}

      {status && <DowntimePanel status={status} />}
      {status && <ConfigPanel status={status} />}
    </>
  );
}
