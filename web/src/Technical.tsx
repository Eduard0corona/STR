import type { Overview } from "./api";
import { pretty, when } from "./format";
import SizerEvents from "./SizerEvents";

type Props = { data: Overview; active: boolean };

/** Diagnóstico: lo que llegó, lo que falló y lo que se mandó al ERP, tal cual. */
export default function Technical({ data, active }: Props) {
  return (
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
  );
}
