import { useState, type FormEvent } from "react";
import { registerLot, sendPlcEvent, simulatePack, type PlcEventBody } from "./api";

// PENDIENTE: quitar este panel antes de salir a producción. En planta lo que manda se liga con los packs, bins y pesos
// reales, así que no se usa en cuanto pase fruta. Hoy es además la única forma de registrar lotes desde el dashboard
// (docs/despliegue.md, «Pendiente»).

type Props = { onDone: () => void };

const STATION_IN = "recepcion";
const STATION_OUT = "salida";

export default function Simulator({ onDone }: Props) {
  const [lotCode, setLotCode] = useState("L-001");
  const [inWeight, setInWeight] = useState("412.5");
  const [outlet, setOutlet] = useState("1");
  const [fruit, setFruit] = useState("1800");
  const [packWeight, setPackWeight] = useState("380");
  const [binCode, setBinCode] = useState("BIN-0001");
  const [outWeight, setOutWeight] = useState("381.2");
  const [message, setMessage] = useState<{ text: string; ok: boolean } | null>(null);
  const [last, setLast] = useState<PlcEventBody | null>(null);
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

  function plc(partial: Omit<PlcEventBody, "eventId" | "occurredAt">) {
    const body: PlcEventBody = { ...partial, eventId: String(Date.now()), occurredAt: new Date().toISOString() };
    setLast(body);
    return run(() => sendPlcEvent(body));
  }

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
      <p className="hint">Cada botón manda a STR lo mismo que mandaría el equipo real. Sigue el orden de arriba hacia abajo.</p>

      <form onSubmit={submit(() => void run(() => registerLot(lotCode)))}>
        <span className="step">0</span>
        <label htmlFor="sim-lot">Lote esperado</label>
        <input id="sim-lot" value={lotCode} onChange={(e) => setLotCode(e.target.value)} />
        <button disabled={busy}>Registrar lote</button>
      </form>

      <form onSubmit={submit(() => void plc({ type: "LotCodeRead", station: STATION_IN, lotCode }))}>
        <span className="step">1</span>
        <span className="who">PLC</span>
        <span className="desc">Lee el código <code>{lotCode || "(vacío)"}</code> en recepción</span>
        <button disabled={busy}>Leer código</button>
      </form>

      <form onSubmit={submit(() => void plc({ type: "InboundBinWeighed", station: STATION_IN, weightKg: Number(inWeight) }))}>
        <span className="step">2</span>
        <span className="who">PLC</span>
        <label htmlFor="sim-inw">Peso neto de entrada (kg)</label>
        <input id="sim-inw" type="number" step="0.1" min="0" value={inWeight} onChange={(e) => setInWeight(e.target.value)} />
        <button disabled={busy}>Pesar bin</button>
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

      <form
        onSubmit={submit(
          () => void plc({ type: "OutboundBinWeighed", station: STATION_OUT, binCode, outletId: Number(outlet), weightKg: Number(outWeight) }),
        )}
      >
        <span className="step">4</span>
        <span className="who">PLC</span>
        <label htmlFor="sim-bin">Código del bin</label>
        <input id="sim-bin" value={binCode} onChange={(e) => setBinCode(e.target.value)} />
        <label htmlFor="sim-outw">Peso neto (kg)</label>
        <input id="sim-outw" type="number" step="0.1" min="0" value={outWeight} onChange={(e) => setOutWeight(e.target.value)} />
        <button disabled={busy}>Leer y pesar bin de salida</button>
      </form>

      <div className="row">
        <button
          type="button"
          className="secondary"
          disabled={busy || !last}
          onClick={() => last && void run(() => sendPlcEvent(last))}
        >
          Reenviar el último evento del PLC
        </button>
        <span className="hint">Prueba la idempotencia: STR debe descartarlo.</span>
      </div>

      {message && (
        <p className={message.ok ? "msg ok" : "msg bad"} role="status">
          {message.text}
        </p>
      )}
    </section>
  );
}
