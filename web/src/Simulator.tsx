import { useState, type FormEvent } from "react";
import {
  getPlcReadStatus,
  registerLot,
  sendPlcDecision,
  sendPlcOutboundBin,
  sendPlcRead,
  sendPlcWeight,
  simulatePack,
  type PlcDecisionBody,
  type PlcOutboundBinBody,
  type PlcReadBody,
  type PlcReadReply,
  type PlcReadState,
  type PlcWeightBody,
} from "./api";
import { fullDate, kg } from "./format";

// PENDIENTE: quitar este panel antes de salir a producción. En planta lo que manda se liga con los packs, bins y pesos
// reales, así que no se usa en cuanto pase fruta. Hoy es además la única forma de registrar lotes desde el dashboard
// (docs/despliegue.md, «Pendiente»).

type Props = { onDone: () => void };

// Todo va por el contrato v1, como lo mandará el PLC, pero con su propia estación: sus requestId no se cruzan con los
// de las estaciones reales, y en las vistas se distingue qué vino del simulador.
const STATION_IN = "simulador";
const STATION_OUT = "simulador-salida";

const READ_STATE: Record<PlcReadState, string> = {
  valid: "válida",
  review: "en revisión",
  released: "liberada por el operador",
  rejected: "rechazada por el operador",
  pending: "pendiente: STR todavía no la procesa",
  failed: "STR no pudo procesarla",
};

// Cortos, como los del PLC, y distintos en cada clic aunque se recargue la página.
const newId = (kind: string) => `SIM-${kind}-${Date.now().toString(36).toUpperCase()}`;
const now = () => new Date().toISOString();

function describeRead(body: PlcReadBody, reply: PlcReadReply): string {
  const read = `Lectura ${body.requestId}`;
  if (reply.status === "pending")
    return `${read}: STR la guardó, pero no alcanzó a decidir en 3 s (202). El PLC deja el bin detenido y consulta el estado.`;
  if (reply.decision === "valid") return `${read}: válida (lote ${reply.lotCode}). El PLC suelta el bin.`;
  if (reply.decision === "review")
    return `${read}: en revisión (${reply.reason ?? "sin motivo"}). El PLC deja el bin detenido hasta que el operador decida con el botón del panel (paso 1b).`;
  return `${read}: ${reply.reason ?? "STR no pudo procesarla."}`;
}

/** El último request que mandó el «PLC», para reenviarlo como lo haría desde su CSV. */
type LastRequest = { label: string; resend: () => Promise<string> };

export default function Simulator({ onDone }: Props) {
  const [lotCode, setLotCode] = useState("L-001");
  const [inWeight, setInWeight] = useState("412.5");
  const [readRequestId, setReadRequestId] = useState("");
  const [outlet, setOutlet] = useState("1");
  const [fruit, setFruit] = useState("1800");
  const [packWeight, setPackWeight] = useState("380");
  const [binCode, setBinCode] = useState("BIN-0001");
  const [outWeight, setOutWeight] = useState("381.2");
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  const [lastRead, setLastRead] = useState<string | null>(null);
  const [last, setLast] = useState<LastRequest | null>(null);
  const [busy, setBusy] = useState(false);

  async function run(action: () => Promise<string>) {
    setBusy(true);
    try {
      setMessage({ text: await action(), ok: true });
      onDone();
    } catch (e) {
      setMessage({ text: e instanceof Error ? e.message : "Falló el envío", ok: false });
    } finally {
      setBusy(false);
    }
  }

  function read() {
    const body: PlcReadBody = { requestId: newId("L"), station: STATION_IN, lotCode, occurredAt: now() };
    const send = async (b: PlcReadBody) => describeRead(b, await sendPlcRead(b));
    setLastRead(body.requestId);
    setReadRequestId(body.requestId);
    setLast({ label: `la lectura ${body.requestId}`, resend: () => send({ ...body, resent: true }) });
    return run(() => send(body));
  }

  function weigh() {
    const body: PlcWeightBody = {
      requestId: newId("P"),
      station: STATION_IN,
      readRequestId: readRequestId.trim(),
      netWeightKg: Number(inWeight),
      occurredAt: now(),
    };
    const send = async (b: PlcWeightBody) =>
      (await sendPlcWeight(b)).duplicate
        ? `Duplicado: STR ya tenía el peso ${b.requestId} y lo descartó.`
        : `STR recibió el peso ${b.requestId}: ${kg(b.netWeightKg)} para la lectura ${b.readRequestId}. Lo deja en el bin de esa lectura, aunque esté en revisión; si la lectura no ha llegado, lo liga cuando llegue, y si ya tenía peso, lo deja en «Pesos sin lectura», en la vista Técnico.`;
    setLast({ label: `el peso ${body.requestId}`, resend: () => send({ ...body, resent: true }) });
    return run(() => send(body));
  }

  function decide(readId: string, decision: PlcDecisionBody["decision"]) {
    const body: PlcDecisionBody = {
      requestId: newId("D"),
      station: STATION_IN,
      readRequestId: readId,
      decision,
      occurredAt: now(),
    };
    const send = async (b: PlcDecisionBody) =>
      (await sendPlcDecision(b)).duplicate
        ? `Duplicado: STR ya tenía la decisión ${b.requestId} y la descartó.`
        : `STR recibió la decisión del panel: ${b.decision === "released" ? "liberar" : "rechazar"} el bin de la lectura ${b.readRequestId}. Vale la primera decisión de cada bin. Un rechazo también saca de su lote a un bin validado; liberar un bin validado no cambia nada, y liberar uno sin lote registrado lo deja rechazado. Si la lectura no ha llegado, la aplica cuando llegue.`;
    setLast({ label: `la decisión ${body.requestId}`, resend: () => send({ ...body, resent: true }) });
    return run(() => send(body));
  }

  function outbound() {
    const body: PlcOutboundBinBody = {
      requestId: newId("S"),
      station: STATION_OUT,
      outletId: Number(outlet),
      binCode,
      // Sin peso, el campo no va: el contrato lo permite y el bin no se manda al ERP hasta tener peso.
      netWeightKg: outWeight.trim() === "" ? undefined : Number(outWeight),
      occurredAt: now(),
    };
    const send = async (b: PlcOutboundBinBody) =>
      (await sendPlcOutboundBin(b)).duplicate
        ? `Duplicado: STR ya tenía el bin de salida ${b.requestId} y lo descartó.`
        : `STR recibió el bin de salida ${b.binCode} de la salida ${b.outletId}: lo liga con el pack más antiguo sin bin de esa salida.`;
    setLast({ label: `el bin de salida ${binCode}`, resend: () => send({ ...body, resent: true }) });
    return run(() => send(body));
  }

  const status = (requestId: string) => async () => {
    const s = await getPlcReadStatus(STATION_IN, requestId);
    const decided = s.decidedAt ? `, ${fullDate(s.decidedAt)}` : "";
    return `Estado de la lectura ${requestId}: ${READ_STATE[s.status]}${decided}.`;
  };

  const submit = (fn: () => void) => (e: FormEvent) => {
    e.preventDefault();
    fn();
  };

  return (
    <section className="panel sim">
      <h2>Simulador de la línea</h2>
      <p className="msg warn">
        Solo para pruebas sin fruta en la línea: lo que mandes aquí entra a la base de STR y se liga con los packs, bins y
        pesos reales.
      </p>
      <p className="hint">
        Cada botón manda a STR lo mismo que mandaría el equipo real. Sigue el orden de arriba hacia abajo. Todo va por el
        contrato v1 del PLC, con las estaciones <code>{STATION_IN}</code> y <code>{STATION_OUT}</code>.
      </p>

      <form onSubmit={submit(() => void run(() => registerLot(lotCode)))}>
        <span className="step">0</span>
        <label htmlFor="sim-lot">Lote esperado</label>
        <input id="sim-lot" value={lotCode} onChange={(e) => setLotCode(e.target.value)} />
        <button disabled={busy}>Registrar lote</button>
      </form>

      <form onSubmit={submit(() => void read())}>
        <span className="step">1</span>
        <span className="who">PLC</span>
        <span className="desc">
          Detiene el bin y lee el código <code>{lotCode || "(vacío)"}</code>; STR contesta si puede seguir
        </span>
        <button disabled={busy}>Leer código</button>
      </form>

      <div className="row">
        <button
          type="button"
          className="secondary"
          disabled={busy || !lastRead}
          onClick={() => lastRead && void run(status(lastRead))}
        >
          Consultar estado
        </button>
        <span className="hint">
          {lastRead ? (
            <>
              Si STR contestó 202, el PLC consulta el estado de <code>{lastRead}</code>.
            </>
          ) : (
            "Después de leer un código, el PLC puede consultar su estado."
          )}
        </span>
      </div>

      <div className="row">
        <span className="step">1b</span>
        <span className="who">Panel</span>
        <span className="desc">
          {lastRead ? (
            <>
              Si quedó en revisión, el operador decide con el botón y el PLC avisa a STR (lectura <code>{lastRead}</code>)
            </>
          ) : (
            "Si una lectura queda en revisión, el operador decide con el botón del panel"
          )}
        </span>
        <button type="button" disabled={busy || !lastRead} onClick={() => lastRead && void decide(lastRead, "released")}>
          Continuar
        </button>
        <button
          type="button"
          className="secondary"
          disabled={busy || !lastRead}
          onClick={() => lastRead && void decide(lastRead, "rejected")}
        >
          Rechazar
        </button>
      </div>

      <form onSubmit={submit(() => void weigh())}>
        <span className="step">2</span>
        <span className="who">PLC</span>
        <label htmlFor="sim-inw">Peso neto de entrada (kg)</label>
        <input id="sim-inw" type="number" step="0.1" min="0" value={inWeight} onChange={(e) => setInWeight(e.target.value)} />
        <label htmlFor="sim-read">De la lectura</label>
        <input
          id="sim-read"
          value={readRequestId}
          placeholder="lee un código"
          onChange={(e) => setReadRequestId(e.target.value)}
        />
        <button disabled={busy || readRequestId.trim() === ""}>Pesar bin</button>
      </form>

      <form onSubmit={submit(() => void run(() => simulatePack(Number(outlet), Number(fruit), Number(packWeight))))}>
        <span className="step">3</span>
        <span className="who">Sizer</span>
        <label htmlFor="sim-outlet">Salida</label>
        <select id="sim-outlet" value={outlet} onChange={(e) => setOutlet(e.target.value)}>
          <option value="1">BF1</option>
          <option value="2">BF2</option>
          <option value="3">BF3</option>
        </select>
        <label htmlFor="sim-fruit">Frutas</label>
        <input id="sim-fruit" type="number" min="0" value={fruit} onChange={(e) => setFruit(e.target.value)} />
        <label htmlFor="sim-pw">Peso (kg)</label>
        <input id="sim-pw" type="number" step="0.1" min="0" value={packWeight} onChange={(e) => setPackWeight(e.target.value)} />
        <button disabled={busy}>Completar pack</button>
      </form>

      <form onSubmit={submit(() => void outbound())}>
        <span className="step">4</span>
        <span className="who">PLC</span>
        <label htmlFor="sim-bin">Código del bin</label>
        <input id="sim-bin" value={binCode} onChange={(e) => setBinCode(e.target.value)} />
        <label htmlFor="sim-outw">Peso neto (kg)</label>
        <input id="sim-outw" type="number" step="0.1" min="0" value={outWeight} onChange={(e) => setOutWeight(e.target.value)} />
        <button disabled={busy}>Leer y pesar bin de salida</button>
      </form>
      <p className="hint">
        El PLC manda el bin con la salida elegida en el paso 3 (M6). Falta confirmar si la numeración de salidas del PLC es
        la misma que la del Sizer.
      </p>

      <div className="row">
        <button type="button" className="secondary" disabled={busy || !last} onClick={() => last && void run(last.resend)}>
          Reenviar el último request del PLC
        </button>
        <span className="hint">
          {last ? `Reenvía ${last.label}, como desde el CSV del PLC: ` : "Como desde el CSV del PLC: "}
          STR contesta lo mismo y no duplica nada.
        </span>
      </div>

      {message && (
        <p className={message.ok ? "msg ok" : "msg bad"} role="status">
          {message.text}
        </p>
      )}
    </section>
  );
}
