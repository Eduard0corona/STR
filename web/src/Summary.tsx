import { useCallback, useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { ApiError, getDaySummary, traceLot, traceOutboundBin, type DayLot, type DaySummary } from "./api";
import { LOT_LABEL, count, dayName, duration, kg, when } from "./format";
import type { TraceKind } from "./Trace";

// Cada minuto y no con cada aviso del tiempo real: en la línea llegan varios por minuto, y un total del día no los
// necesita al instante.
const REFRESH_MS = 60_000;

/** `from`: el día que se consultó. Sin él, a medianoche las cifras de ayer quedarían bajo el título de hoy. */
type Loaded = DaySummary & { at: string; from: number };

const startOf = (d: Date) => new Date(d.getFullYear(), d.getMonth(), d.getDate());
const plural = (n: number, one: string, many: string) => `${count(n)} ${n === 1 ? one : many}`;
const addDays = (d: Date, days: number) => new Date(d.getFullYear(), d.getMonth(), d.getDate() + days);

function Total({ label, value, note, warn }: { label: string; value: string; note: ReactNode; warn?: boolean }) {
  return (
    <section className={`flex flex-col gap-1 rounded-lg border p-3 sm:p-4 ${warn ? "border-transparent bg-warn-soft text-warn" : "border-rule bg-surface"}`}>
      <h3 className={`m-0 text-sm font-normal ${warn ? "" : "text-muted"}`}>{label}</h3>
      <b className="wrap-anywhere text-xl leading-tight sm:text-3xl tabular-nums">{value}</b>
      <span className={`text-sm ${warn ? "" : "text-muted"}`}>{note}</span>
    </section>
  );
}

function ErpPill({ lot }: { lot: DayLot }) {
  const { outboundBins, sentToErp } = lot.totals;
  if (outboundBins === 0) return <span className="pill">Sin bins de salida</span>;
  return outboundBins === sentToErp ? (
    <span className="pill ok">✓ Todo en el ERP</span>
  ) : (
    <span className="pill warn">{count(outboundBins - sentToErp)} sin llegar al ERP</span>
  );
}

function LotRow({ lot, erpConnected, onOpen }: { lot: DayLot; erpConnected: boolean; onOpen: () => void }) {
  const { inboundKg, packedKg, outboundBins } = lot.totals;
  const share = inboundKg > 0 ? Math.min(100, (100 * packedKg) / inboundKg) : null;
  return (
    <li className="flex flex-col gap-2 border-0 border-t border-solid border-rule py-4">
      <div className="flex flex-wrap items-center gap-2">
        <button className="link wrap-anywhere text-base font-semibold" title="Ver la trazabilidad del lote" onClick={onOpen}>
          {lot.code}
        </button>
        {lot.status ? <span className={`pill lot-${lot.status}`}>{LOT_LABEL[lot.status]}</span> : <small>no registrado en STR</small>}
        {erpConnected && (
          <span className="ml-auto">
            <ErpPill lot={lot} />
          </span>
        )}
      </div>
      {share !== null && (
        <div className="h-3 overflow-hidden rounded-full bg-rule" aria-hidden="true">
          <div className="h-full rounded-full bg-accent" style={{ width: `${share}%` }} />
        </div>
      )}
      <span className="text-muted">
        {inboundKg > 0 ? `${kg(packedKg)} empacados de ${kg(inboundKg)} que entraron` : `${kg(packedKg)} empacados, sin bins de entrada con peso`}
        {" · "}
        {plural(outboundBins, "bin", "bins")} de salida
      </span>
    </li>
  );
}

type Props = {
  active: boolean;
  /** Los bins en revisión de este momento; null mientras no se sabe. */
  pendingReview: number | null;
  openTrace: (kind: TraceKind, code: string) => void;
};

/** Lo que un dueño quiere saber al entrar (ADR 0030): cuánta fruta pasó en el día y cómo va cada lote. */
export default function Summary({ active, pendingReview, openTrace }: Props) {
  // null es hoy, y no la fecha de hoy: una página abierta desde ayer tiene que pasar al día nuevo.
  const [chosen, setChosen] = useState<Date | null>(null);
  const [loaded, setData] = useState<Loaded | null>(null);
  const [error, setError] = useState<string | null>(null);
  const latest = useRef(0);

  const load = useCallback(async (background: boolean) => {
    const id = ++latest.current;
    const from = chosen ?? startOf(new Date());
    try {
      const summary = await getDaySummary(from, addDays(from, 1), background);
      if (id !== latest.current) return;
      setData({ ...summary, at: new Date().toISOString(), from: from.getTime() });
      setError(null);
    } catch (e) {
      if (id !== latest.current) return;
      setError(e instanceof ApiError ? e.message : "STR no contesta");
    }
  }, [chosen]);

  useEffect(() => {
    if (!active) return;
    void load(false);
    // Un día que ya pasó casi no cambia: se consulta al abrirlo.
    if (chosen) return;
    const timer = window.setInterval(() => void load(true), REFRESH_MS);
    return () => window.clearInterval(timer);
  }, [active, chosen, load]);

  function go(day: Date) {
    const today = startOf(new Date());
    // Los totales de otro día no se quedan en pantalla bajo la fecha nueva.
    setData(null);
    setError(null);
    setChosen(day >= today ? null : day);
  }

  const shown = chosen ?? startOf(new Date());
  // Solo las cifras del día que dice el título.
  const data = loaded?.from === shown.getTime() ? loaded : null;
  const day = data?.day;

  // La página abierta pasó de día: se pide el nuevo sin esperar al siguiente minuto. No lo pide la persona, así que no
  // cuenta como uso de la sesión.
  const dayChanged = loaded !== null && data === null;
  useEffect(() => {
    if (active && dayChanged) void load(true);
  }, [active, dayChanged, load]);

  return (
    <>
      <div className="flex flex-wrap items-center gap-2">
        <h2 className="m-0 mr-auto text-2xl">{dayName(shown)}</h2>
        <button className="secondary" onClick={() => go(addDays(shown, -1))}>
          Día anterior
        </button>
        {chosen && (
          <>
            <button className="secondary" onClick={() => go(addDays(shown, 1))}>
              Día siguiente
            </button>
            <button onClick={() => go(new Date())}>Hoy</button>
          </>
        )}
      </div>

      {error && (
        <p className="msg bad" role="alert">
          No se pudo consultar el resumen: {error}.{data && ` Lo que ves es de las ${when(data.at)}.`}
        </p>
      )}
      {!day && !error && <p className="hint">Cargando…</p>}
      {day && (
        <>
          {day.downtime.length > 0 && (
            <p className="msg warn">
              STR no estuvo corriendo en parte de este día, y pueden faltar datos:{" "}
              {day.downtime.map((d) => `${when(d.from)} a ${when(d.to)} (${duration(d.from, d.to)})`).join("; ")}.
            </p>
          )}
          <div className="grid grid-cols-2 gap-3 lg:grid-cols-4">
            <Total
              label="Entró a la línea"
              value={kg(day.inboundKg)}
              note={`en ${plural(day.inboundBins, "bin", "bins")}${
                day.inboundWithoutWeight > 0 ? `, ${count(day.inboundWithoutWeight)} de ellos sin peso` : ""
              }`}
            />
            <Total label="Empacado" value={kg(day.packedKg)} note={`en ${plural(day.packs, "pack", "packs")}, según el Sizer`} />
            <Total
              label="Bins de salida"
              value={count(day.outboundBins)}
              note={data.erpConnected ? `En el ERP: ${count(day.sentToErp)}` : "El ERP todavía no está conectado"}
            />
            {!chosen && pendingReview !== null && (
              <Total
                label="Bins detenidos ahora"
                value={count(pendingReview)}
                note={pendingReview > 0 ? "en revisión en la línea" : "Nada en revisión"}
                warn={pendingReview > 0}
              />
            )}
          </div>

          <section className="panel">
            <h2>Lotes con actividad este día</h2>
            <p className="hint">
              Cada lote va con su total, también lo de otros días: su fruta puede entrar un día y empacarse al siguiente. La
              diferencia puede seguir en la línea: no es la merma.
            </p>
            {day.lots.length === 0 ? (
              <p className="hint">Ninguno todavía.</p>
            ) : (
              <ul className="m-0 mt-3 list-none p-0">
                {day.lots.map((l) => (
                  <LotRow key={l.code} lot={l} erpConnected={data.erpConnected} onOpen={() => openTrace("lot", l.code)} />
                ))}
              </ul>
            )}
            {day.lotCount > day.lots.length && (
              <p className="hint">Se muestran {count(day.lots.length)} de {count(day.lotCount)}. Los demás se buscan por su código.</p>
            )}
          </section>
          <p className="hint">Actualizado a las {when(data.at)}.{!chosen && " Se actualiza cada minuto."}</p>
        </>
      )}
      <Find openTrace={openTrace} />
    </>
  );
}

/** Un solo campo: quien trae una etiqueta en la mano no tiene por qué saber si es de un bin o de un lote. */
function Find({ openTrace }: { openTrace: Props["openTrace"] }) {
  const [code, setCode] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const c = code.trim();
    setBusy(true);
    setMessage(null);
    const exists = (search: Promise<unknown>) =>
      search.then(
        () => true,
        (err: unknown) => {
          if (err instanceof ApiError && err.status === 404) return false;
          throw err;
        },
      );
    try {
      if (await exists(traceOutboundBin(c))) openTrace("bin", c);
      else if (await exists(traceLot(c))) openTrace("lot", c);
      else setMessage(`No hay un bin de salida ni un lote con el código ${c}.`);
    } catch (err) {
      setMessage(err instanceof ApiError ? err.message : "STR no contesta. Vuelve a intentarlo.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="panel">
      <h2>Buscar un bin de salida o un lote</h2>
      <form className="flex flex-wrap items-center gap-2" onSubmit={(e) => void submit(e)}>
        <input
          className="min-w-0 flex-1 basis-56"
          aria-label="Código del bin o del lote"
          placeholder="El código, como viene en la etiqueta"
          value={code}
          onChange={(e) => setCode(e.target.value)}
        />
        <button type="submit" disabled={busy || !code.trim()}>
          {busy ? "Buscando…" : "Buscar"}
        </button>
      </form>
      {message && (
        <p className="hint" role="status">
          {message}
        </p>
      )}
    </section>
  );
}
