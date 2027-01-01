import { useEffect, useRef, useState, type FormEvent } from "react";
import { traceLot, traceOutboundBin, type BinTrace, type ErpStatus, type InboundSummary, type LotTrace } from "./api";
import { BIN_LABEL, ERP_LABEL, LOT_LABEL, count, duration, fullDate as time, kg } from "./format";
import StationId from "./StationId";
import Table from "./Table";

export type TraceKind = "bin" | "lot";
type Kind = TraceKind;

/** Una búsqueda pedida desde otra vista; `seq` cambia en cada pedido, aunque sea el mismo código. */
export type TraceRequest = { kind: TraceKind; code: string; seq: number };

function Erp({ erp }: { erp: ErpStatus }) {
  const e = ERP_LABEL[erp.state];
  return (
    <>
      <span className={`pill ${e.cls}`}>{e.label}{erp.state === "Sent" && erp.sentAt ? ` ${time(erp.sentAt)}` : ""}</span>
      {erp.state === "Queued" && erp.attempts > 0 && <small className="wrap"> {erp.attempts} intentos{erp.lastError ? `: ${erp.lastError}` : ""}</small>}
    </>
  );
}

function InboundBins({ inbound }: { inbound: InboundSummary }) {
  if (inbound.count === 0) return <p className="hint">Sin lecturas de entrada con este código.</p>;
  return (
    <details>
      <summary>
        Bins de entrada ({inbound.enteredCount}) · {kg(inbound.netWeightKg)}
        {inbound.count > inbound.enteredCount && ` · ${inbound.count - inbound.enteredCount} en revisión o rechazados, que no cuentan`}
      </summary>
      <Table
        rows={inbound.bins}
        rowKey={(b) => b.id}
        columns={[
          { head: "Hora", cell: (b) => time(b.readAt) },
          { head: "Estación e id", className: "wrap", cell: (b) => <StationId station={b.station} requestId={b.requestId} /> },
          { head: "Estado", cell: (b) => <span className={`pill bin-${b.status}`}>{BIN_LABEL[b.status]}</span> },
          { head: "Peso neto", cell: (b) => kg(b.netWeightKg) },
        ]}
      />
    </details>
  );
}

export default function Trace({ request }: { request: TraceRequest | null }) {
  const [kind, setKind] = useState<Kind>("bin");
  const [code, setCode] = useState("");
  const [bin, setBin] = useState<BinTrace | null>(null);
  const [lot, setLot] = useState<LotTrace | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // Solo cuenta la respuesta de la búsqueda más reciente.
  const latest = useRef(0);

  async function search(k: Kind, value: string) {
    const c = value.trim();
    if (!c) return;
    const id = ++latest.current;
    setKind(k);
    setCode(c);
    setBusy(true);
    setError(null);
    try {
      if (k === "bin") {
        const result = await traceOutboundBin(c);
        if (id !== latest.current) return;
        setBin(result);
        setLot(null);
      } else {
        const result = await traceLot(c);
        if (id !== latest.current) return;
        setLot(result);
        setBin(null);
      }
    } catch (e) {
      if (id !== latest.current) return;
      setError(e instanceof Error ? e.message : "No se pudo consultar STR");
      setBin(null);
      setLot(null);
    } finally {
      if (id === latest.current) setBusy(false);
    }
  }

  useEffect(() => {
    if (request) void search(request.kind, request.code);
    // Solo un pedido nuevo dispara la búsqueda: search se crea en cada render.
  }, [request?.seq]);

  function submit(e: FormEvent) {
    e.preventDefault();
    void search(kind, code);
  }

  return (
    <section className="panel trace">
      <h2>Trazabilidad</h2>
      <form className="row" onSubmit={submit}>
        <select id="trace-kind" aria-label="Buscar por" value={kind} onChange={(e) => setKind(e.target.value as Kind)}>
          <option value="bin">Bin de salida</option>
          <option value="lot">Lote</option>
        </select>
        <input
          id="trace-code"
          aria-label="Código"
          placeholder={kind === "bin" ? "BIN-0001" : "L-001"}
          value={code}
          onChange={(e) => setCode(e.target.value)}
        />
        <button type="submit" disabled={busy || !code.trim()}>{busy ? "Buscando…" : "Buscar"}</button>
      </form>
      <p className="hint">
        De un bin de salida: de qué lotes vino su fruta. De un lote: a qué bins de salida fue y si llegó al ERP. La fruta se
        mezcla en la línea, así que se sabe de qué lotes vino un bin, no de qué bins de entrada exactos.
      </p>

      {error && <p className="msg bad">{error}</p>}

      {bin?.matches.map((m) => (
        <div className="result" key={m.id}>
          <div className="row">
            <h3>{m.binCode}</h3>
            <span>salida {m.outletId} · {kg(m.netWeightKg)} · {time(m.readAt)}</span>
            <Erp erp={m.erp} />
          </div>
          {m.pack ? (
            <p>
              Pack {m.pack.sizerPackId} de {m.pack.outletName || `la salida ${m.pack.outletId}`} · {m.pack.productName} ·{" "}
              {m.pack.fruitCount} frutas · {kg(m.pack.sizerWeightKg)} según el Sizer
            </p>
          ) : (
            <p className="hint">Todavía sin pack: se liga cuando llegue el PackComplete de su salida.</p>
          )}
          {m.lots.length > 0 && (
            <Table
              rows={m.lots}
              rowKey={(l) => l.lotCode}
              columns={[
                { head: "Lote", cell: (l) => <button className="link" onClick={() => void search("lot", l.lotCode)}>{l.lotCode}</button> },
                {
                  head: "Estado",
                  cell: (l) =>
                    l.lotStatus ? <span className={`pill lot-${l.lotStatus}`}>{LOT_LABEL[l.lotStatus]}</span> : <small>no registrado en STR</small>,
                },
                { head: "Frutas", cell: (l) => count(l.fruitCount) },
                { head: "Peso en el pack", cell: (l) => kg(l.weightKg) },
                {
                  head: "Parte",
                  cell: (l) => {
                    const total = m.lots.reduce((s, x) => s + x.weightKg, 0);
                    return total > 0 ? `${Math.round((100 * l.weightKg) / total)} %` : "";
                  },
                },
                { head: "Entrada", cell: (l) => <>{l.inbound.enteredCount} bins · {kg(l.inbound.netWeightKg)}</> },
              ]}
            />
          )}
        </div>
      ))}
      {bin && bin.matches.length > 1 && (
        <p className="hint">Este código aparece en {bin.matches.length} bins: se muestran del más reciente al más viejo.</p>
      )}

      {lot && (
        <div className="result">
          <div className="row">
            <h3>{lot.code}</h3>
            {lot.lot ? (
              <span className={`pill lot-${lot.lot.status}`}>{LOT_LABEL[lot.lot.status]}</span>
            ) : (
              <small>no registrado en STR</small>
            )}
            {lot.lot?.sizerBatchId != null && <small>lote {lot.lot.sizerBatchId} en el Sizer</small>}
          </div>
          {lot.downtime.length > 0 && (
            <div className="msg warn">
              STR no estuvo corriendo durante parte de este lote. Si el PLC no reenvía lo que no pudo entregar (pregunta
              abierta M4), pueden faltar lecturas, pesos o bins de salida de esos periodos; y packs del Sizer, si no se
              recuperaron al volver.
              <ul>
                {lot.downtime.map((d) => (
                  <li key={d.from}>
                    {time(d.from)} a {time(d.to)} ({duration(d.from, d.to)}){d.clean ? "" : ", se cayó: el inicio es aproximado"}
                  </li>
                ))}
              </ul>
            </div>
          )}
          <div className="totals">
            <div><b>{kg(lot.totals.inboundKg)}</b><small>entraron</small></div>
            <div><b>{kg(lot.totals.packedKg)}</b><small>en packs del Sizer</small></div>
            <div><b>{lot.totals.outboundBins}</b><small>bins de salida</small></div>
            <div><b>{lot.totals.sentToErp}</b><small>enviados al ERP</small></div>
          </div>
          {lot.packs.length > 0 ? (
            <Table
              rows={lot.packs}
              rowKey={(p) => p.pack.id}
              columns={[
                { head: "Pack", cell: (p) => p.pack.sizerPackId },
                { head: "Salida", cell: (p) => p.pack.outletName || p.pack.outletId },
                { head: "Producto", cell: (p) => p.pack.productName },
                { head: "Frutas del lote", cell: (p) => count(p.fruitCountFromLot) },
                { head: "Peso del lote", cell: (p) => kg(p.weightKgFromLot) },
                {
                  head: "Bin de salida",
                  cell: (p) =>
                    p.outboundBin ? (
                      <button className="link" onClick={() => void search("bin", p.outboundBin!.binCode)}>{p.outboundBin.binCode}</button>
                    ) : (
                      <span className="pill warn">esperando bin</span>
                    ),
                },
                { head: "ERP", cell: (p) => p.outboundBin && <Erp erp={p.outboundBin.erp} /> },
              ]}
            />
          ) : (
            <p className="hint">Este lote todavía no aparece en ningún pack del Sizer.</p>
          )}
          <InboundBins inbound={lot.inbound} />
        </div>
      )}
    </section>
  );
}
