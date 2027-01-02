import type { ReactNode } from "react";
import type { Overview, SystemStatus } from "./api";
import { DiagnosticsPanel } from "./Diagnostics";
import { ConfigPanel, DowntimePanel, HealthPanel } from "./Health";
import { count, kg, pretty, when } from "./format";
import SizerEvents from "./SizerEvents";
import Table from "./Table";

type Props = {
  data: Overview | null;
  active: boolean;
  status: SystemStatus | null;
  statusError: string | null;
  refreshStatus: () => void;
};

/** Una lista de cosas por revisar. `none` es lo que quiere decir que esté vacía; `body`, lo que se ve si no lo está. */
type Check = { title: string; aside?: string; empty: boolean; none: string; body: ReactNode };

function overviewChecks(data: Overview): Check[] {
  return [
    {
      title: "Eventos que no se pudieron procesar",
      empty: data.inboxFailed.length === 0,
      none: "Lo que llegó ya se procesó o está en cola.",
      body: (
        <>
          <p className="hint">
            Los 10 más recientes con al menos un intento fallido: los que siguen reintentando y los que se abandonaron.
          </p>
          <Table
            rows={data.inboxFailed}
            rowKey={(m) => m.id}
            columns={[
              { head: "Origen", cell: (m) => m.source },
              { head: "Tipo", cell: (m) => m.eventType },
              { head: "Intentos", cell: (m) => m.attempts },
              { head: "Error", className: "wrap", long: true, cell: (m) => m.lastError },
            ]}
          />
        </>
      ),
    },
    {
      title: "Pesos sin lectura",
      aside: `${count(data.unlinkedWeights.total)} sin ligar`,
      empty: data.unlinkedWeights.total === 0,
      none: "Cada peso que llegó quedó en un bin.",
      body: (
        <>
          <p className="hint">
            Pesos de recepción que no quedaron en ningún bin. Solo los que esperan su lectura («Su lectura todavía no
            llega») se ligan solos cuando llega y dejan esta lista. Los demás no se mueven: anota la hora y la estación y
            revísalos con la línea.
          </p>
          <Table
            rows={data.unlinkedWeights.weights}
            rowKey={(w) => w.id}
            columns={[
              { head: "Pesado", cell: (w) => when(w.weighedAt) },
              { head: "Estación", cell: (w) => w.station },
              { head: "Peso", cell: (w) => kg(w.netWeightKg) },
              { head: "Lectura", cell: (w) => w.readRequestId ?? "—" },
              { head: "Por qué", className: "wrap", long: true, cell: (w) => w.reason },
            ]}
          />
        </>
      ),
    },
    {
      title: "Decisiones del panel sin lectura",
      aside: `${count(data.waitingDecisions.total)} esperando`,
      empty: data.waitingDecisions.total === 0,
      none: "Cada decisión del botón del panel encontró su lectura.",
      body: (
        <>
          <p className="hint">
            El operador decidió con el botón del panel, pero la lectura de ese bin no ha llegado a STR. Normalmente llega
            en seguida, con el reenvío del CSV del PLC, y la decisión se aplica sola. Si una se queda aquí, esa lectura no
            llegó: revisa con la línea qué pasó con el bin.
          </p>
          <Table
            rows={data.waitingDecisions.decisions}
            rowKey={(d) => d.id}
            columns={[
              { head: "Decidida", cell: (d) => when(d.decidedAt) },
              { head: "Estación", cell: (d) => d.station },
              { head: "Lectura", cell: (d) => d.readRequestId },
              { head: "Decisión", cell: (d) => (d.released ? "Liberar" : "Rechazar") },
              { head: "Quién", cell: (d) => d.operator ?? "panel del PLC" },
            ]}
          />
        </>
      ),
    },
    {
      title: "Liberadas a mano desde el CSV",
      aside: `${count(data.csvReads.total)} en total · ${count(data.csvReads.last30Days)} en 30 días`,
      empty: data.csvReads.total === 0,
      none: "No ha llegado del CSV del PLC ningún bin que el operador dejara pasar a mano.",
      body: (
        <>
          <p className="hint">
            Bins que el operador validó a mano y dejó pasar mientras STR estaba caído, y que el PLC reenvió desde su CSV.
            STR los registra tal como llegaron, con el lote de su código aunque no estuviera registrado, y sin lote si
            fueron «No read». Sirve para ver si esto pasa seguido o muy de vez en cuando. Las 20 más recientes:
          </p>
          <Table
            rows={data.csvReads.reads}
            rowKey={(r) => r.id}
            columns={[
              { head: "Leída", cell: (r) => when(r.readAt) },
              { head: "Estación", cell: (r) => r.station },
              { head: "Lectura", cell: (r) => r.requestId ?? "—" },
              { head: "Lote", cell: (r) => r.lotCode || "sin código" },
              { head: "STR no la habría validado por", className: "wrap", long: true, cell: (r) => r.reason ?? "—" },
            ]}
          />
        </>
      ),
    },
    {
      title: "Decisiones del panel con motivo",
      empty: data.notedDecisions.length === 0,
      none: "STR aplicó cada decisión del botón del panel tal como llegó.",
      body: (
        <>
          <p className="hint">
            Las 20 más recientes que STR no aplicó tal como llegaron. Un bin liberado sin lote registrado o sin código
            quedó rechazado: si sigue en la línea, hay que sacarlo a mano. Una decisión ignorada no cambió el bin.
          </p>
          <Table
            rows={data.notedDecisions}
            rowKey={(d) => d.id}
            columns={[
              { head: "Decidida", cell: (d) => when(d.decidedAt) },
              { head: "Estación", cell: (d) => d.station },
              { head: "Lectura", cell: (d) => d.readRequestId },
              { head: "Decisión", cell: (d) => (d.released ? "Liberar" : "Rechazar") },
              {
                head: "Qué hizo STR",
                className: "wrap",
                long: true,
                cell: (d) => <>{d.outcome === "Ignored" ? "Ignorada" : "Aplicada"}: {d.note}</>,
              },
            ]}
          />
        </>
      ),
    },
  ];
}

function rejectionsCheck(rejections: SystemStatus["plcRejections"]): Check {
  return {
    title: "Requests del PLC rechazados",
    aside: "los 20 más recientes",
    // null no es «ninguno»: no se pudo preguntar.
    empty: rejections?.length === 0,
    none: "STR aceptó todo lo que mandó el PLC.",
    body:
      rejections === null ? (
        <p className="hint">No se pudo consultar: la base no responde. Mientras tanto, cada rechazo queda en el log de STR.</p>
      ) : (
        <Table
          rows={rejections}
          rowKey={(r, i) => `${r.at}-${i}`}
          columns={[
            { head: "Hora", cell: (r) => when(r.at) },
            { head: "Respuesta", cell: (r) => r.statusCode },
            { head: "Endpoint", className: "wrap", long: true, cell: (r) => <code>{r.endpoint}</code> },
            { head: "Estación e id", className: "wrap", cell: (r) => [r.station, r.requestId].filter(Boolean).join(" · ") || "—" },
            { head: "Motivo", className: "wrap", long: true, cell: (r) => r.reason },
          ]}
        />
      ),
  };
}

/** Diagnóstico: lo que llegó, lo que falló y lo que se mandó al ERP, tal cual. */
export default function Technical({ data, active, status, statusError, refreshStatus }: Props) {
  // Cada fuente aporta lo suyo solo si contestó: de lo que no se sabe no se dice que esté vacío.
  const checks = [...(data ? overviewChecks(data) : []), ...(status ? [rejectionsCheck(status.plcRejections)] : [])];
  const quiet = checks.filter((c) => c.empty);

  return (
    <>
      <HealthPanel status={status} error={statusError} onChanged={refreshStatus} />
      <DiagnosticsPanel />

      {checks.filter((c) => !c.empty).map((c) => (
        <section className="panel" key={c.title}>
          <h2>{c.title} {c.aside && <small>{c.aside}</small>}</h2>
          {c.body}
        </section>
      ))}
      {quiet.length > 0 && (
        <section className="panel">
          <h2>Sin nada que revisar</h2>
          <ul className="m-0 grid list-none gap-x-8 gap-y-2 p-0 md:grid-cols-2">
            {quiet.map((c) => (
              <li key={c.title}>
                <b className="font-semibold">{c.title}</b>
                <div className="text-muted">{c.none}</div>
              </li>
            ))}
          </ul>
        </section>
      )}

      {/* La salud no depende del overview: si la base no responde, el overview falla y la salud sigue ahí. */}
      {data && (
      <>
      {/* Se refresca con cada aviso de SignalR y, mientras esta vista está abierta, cada 5 s (ver SizerEvents). */}
      <SizerEvents refreshKey={data} active={active} />

      <section className="panel">
        <h2>
          Envíos al ERP <small>últimos 20</small>
        </h2>
        {data.outbox.length === 0 ? (
          <p className="hint">Nada enviado todavía.</p>
        ) : (
          <Table
            rows={data.outbox}
            rowKey={(m) => m.id}
            columns={[
              { head: "Creado", cell: (m) => when(m.createdAt) },
              { head: "Destino", cell: (m) => m.destination },
              {
                head: "Estado",
                cell: (m) => (
                  <>
                    {!m.processedAt ? (
                      <span className="pill warn">en cola</span>
                    ) : m.destination === "log" ? (
                      // «log» no es un ERP: no se envió a ningún lado (ErpState.LogOnly en Trazabilidad).
                      <span className="pill">solo en el log {when(m.processedAt)}</span>
                    ) : (
                      <span className="pill ok">enviado {when(m.processedAt)}</span>
                    )}
                    {m.lastError && <div><small className="wrap">{m.lastError}</small></div>}
                  </>
                ),
              },
              { head: "Intentos", cell: (m) => m.attempts },
              {
                head: "Clave de idempotencia y contenido",
                className: "payload-cell",
                long: true,
                cell: (m) => (
                  <>
                    <code>{m.idempotencyKey}</code>
                    <details>
                      <summary>Contenido</summary>
                      <pre>{pretty(m.payload)}</pre>
                    </details>
                  </>
                ),
              },
            ]}
          />
        )}
      </section>
      </>
      )}

      {status && <DowntimePanel status={status} />}
      {status && <ConfigPanel status={status} />}
    </>
  );
}
