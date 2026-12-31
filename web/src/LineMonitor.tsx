import { useEffect, useState, type ReactNode } from "react";
import type { Overview, PendingReview } from "./api";
import { clock, count, kg, when } from "./format";
import StationId from "./StationId";
import type { ConnectionStatus } from "./useOverview";

type PendingBin = PendingReview["bins"][number];

/** Los que caben sin bajar la página en un monitor de 1366 × 768 o de 1920 × 1080: colgado, nadie lo desplaza. */
const SHOWN = 6;

/** Los motivos de TraceabilityService que explica docs/operacion.md, «Recepción». */
const KNOWN_REASONS = ["Código vacío", "Lote no registrado", "Lote ya cerrado"];

/**
 * Qué hacer con un bin en revisión, según cómo está su lote ahora y no cuando se leyó: si un supervisor lo registró
 * mientras tanto, el bin ya se puede liberar. Con un motivo que no se conoce no se da instrucción, antes que una
 * equivocada. PENDIENTE: el lote cerrado depende de E15 (rechazar el bin o reabrir el lote).
 */
function whatToDo(bin: PendingBin): string | null {
  if (!KNOWN_REASONS.includes(bin.reviewReason ?? "")) return null;
  if (!bin.lotCode || bin.lotStatus === null) return "No presiones continuar: sácalo a mano";
  if (bin.lotStatus === "Closed") return "Continúa solo si ese lote de verdad sigue";
  return "Ya está registrado: revísalo y continúa";
}

function Clock() {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  return <time className="font-semibold tabular-nums">{clock(now)}</time>;
}

function StoppedBin({ bin }: { bin: PendingBin }) {
  const action = whatToDo(bin);
  return (
    <li className="flex flex-col gap-1 rounded-lg bg-surface p-3 text-ink 2xl:p-5">
      <span className="text-sm text-muted 2xl:text-lg">
        <StationId station={bin.station} requestId={bin.requestId} /> · {when(bin.readAt)}
      </span>
      <span className="wrap-anywhere font-mono text-2xl font-bold 2xl:text-4xl">{bin.lotCode || "(sin código)"}</span>
      <span className="text-base 2xl:text-xl">{bin.reviewReason ?? "Sin motivo registrado"}</span>
      {action && <b className="text-base 2xl:text-2xl">{action}</b>}
    </li>
  );
}

function Fact({ label, children, note }: { label: string; children: ReactNode; note?: ReactNode }) {
  return (
    <section className="flex flex-col gap-1 rounded-lg border border-rule bg-surface p-3 2xl:p-5">
      <h2 className="m-0 text-sm font-normal text-muted 2xl:text-lg">{label}</h2>
      <div className="wrap-anywhere text-2xl font-bold leading-tight tabular-nums 2xl:text-4xl">{children}</div>
      {note && <span className="text-sm text-muted 2xl:text-lg">{note}</span>}
    </section>
  );
}

type Props = {
  data: Overview | null;
  status: ConnectionStatus;
  error: string | null;
  warning: string | null;
  warningAt: string | null;
  onCloseWarning: () => void;
};

/**
 * Operación en una pantalla de la planta (ADR 0029): se lee de lejos y sin tocarla. Lo detenido ocupa casi todo; las
 * tablas de actividad siguen en el dashboard de cada persona.
 */
export default function LineMonitor({ data, status, error, warning, warningAt, onCloseWarning }: Props) {
  const offline = error !== null || status === "reconectando" || status === "desconectado";
  const pending = data?.pendingReview;
  const last = data?.inboundBins.find((b) => b.status === "Validated");
  const waiting = data?.packs.filter((p) => p.binCode === null) ?? [];

  return (
    <div className="flex flex-1 flex-col gap-2 2xl:gap-4">
      <div className="flex flex-wrap items-center justify-between gap-2 text-base 2xl:text-2xl">
        <span className={`rounded-full px-3 font-medium ${offline ? "bg-bad-soft text-bad" : status === "conectado" ? "bg-ok-soft text-ok" : "bg-warn-soft text-warn"}`}>
          {offline ? "✕ Sin conexión" : status === "conectado" ? "✓ Conectado" : "Conectando…"}
        </span>
        <Clock />
      </div>

      {/* Sin esto, una pantalla congelada con «nada detenido» parecería una línea sana. */}
      {offline && (
        <p className="m-0 rounded-lg bg-bad-soft p-3 text-lg font-semibold text-bad 2xl:p-5 2xl:text-3xl" role="alert">
          {data ? "Lo que ves puede no estar al día." : "Todavía no hay datos de la línea."} STR no contesta; se vuelve a intentar solo.
        </p>
      )}
      {warning && (
        <p className="m-0 flex flex-wrap items-center gap-x-4 gap-y-1 rounded-lg bg-bad-soft p-3 text-lg font-semibold text-bad 2xl:p-5 2xl:text-3xl" role="alert">
          <span className="flex-1 basis-60">
            {warningAt && <span className="font-normal tabular-nums">{when(warningAt)} </span>}
            {warning}
          </span>
          <button className="link text-base text-bad" onClick={onCloseWarning}>
            Cerrar
          </button>
        </p>
      )}

      {!data || !pending ? (
        !offline && <p className="hint">Cargando…</p>
      ) : (
        <>
          {pending.total > 0 ? (
            <section className="flex flex-1 flex-col gap-3 rounded-xl border-4 border-warn bg-warn-soft p-2 text-warn 2xl:gap-4 2xl:p-5">
              <h2 className="m-0 flex items-center gap-4 text-xl font-bold leading-tight 2xl:gap-8 2xl:text-5xl">
                <span className="text-6xl leading-none tabular-nums 2xl:text-[7rem]">{count(pending.total)}</span>
                <span className="flex-1">{pending.total === 1 ? "bin detenido en la línea" : "bins detenidos en la línea"}</span>
                {pending.total > SHOWN && (
                  <span className="text-right text-sm font-semibold 2xl:text-2xl">
                    Y {count(pending.total - SHOWN)} más.
                    <br />
                    Aquí, los {SHOWN} que llevan más tiempo.
                  </span>
                )}
              </h2>
              <ul className="m-0 grid list-none grid-cols-1 gap-3 p-0 sm:grid-cols-2 lg:grid-cols-3 2xl:gap-4">
                {pending.bins.slice(0, SHOWN).map((b) => (
                  <StoppedBin key={b.id} bin={b} />
                ))}
              </ul>
            </section>
          ) : offline ? (
            // Sin conexión no se afirma que no haya nada: pudo detenerse un bin después de la última consulta.
            <section className="flex flex-1 flex-col items-center justify-center gap-2 rounded-xl border border-rule bg-surface p-6 text-center text-muted">
              <h2 className="m-0 text-2xl font-bold 2xl:text-5xl">No se sabe si hay bins detenidos</h2>
              <p className="m-0 text-base 2xl:text-2xl">En la última consulta no había ninguno. Revisa la línea.</p>
            </section>
          ) : (
            <section className="flex flex-1 flex-col items-center justify-center gap-2 rounded-xl bg-ok-soft p-6 text-center text-ok">
              <h2 className="m-0 text-3xl font-bold 2xl:text-7xl">✓ Nada detenido</h2>
              <p className="m-0 text-base 2xl:text-2xl">No hay bins en revisión.</p>
            </section>
          )}

          {data.inboxFailed.length > 0 && (
            <p className="m-0 rounded-lg bg-bad-soft p-3 text-base font-semibold text-bad 2xl:text-2xl">
              Hay eventos que no se pudieron procesar. Avisa a Soporte.
            </p>
          )}

          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3 2xl:gap-5">
            <Fact label={data.activeLots.length > 1 ? "Lotes activos" : "Lote activo"}>
              {data.activeLots.length === 0 ? "Ninguno" : data.activeLots.map((l) => l.code).join(", ")}
            </Fact>
            <Fact label="Último bin validado" note={last && `${last.lotCode}, ${when(last.readAt)}`}>
              {last ? kg(last.netWeightKg) : "Ninguno"}
            </Fact>
            <Fact
              label="Packs esperando bin"
              note={
                waiting.length > 0
                  ? `Salida ${[...new Set(waiting.map((p) => p.outletName || p.outletId))].join(", ")}, de los 30 packs más recientes`
                  : "De los 30 packs más recientes"
              }
            >
              {count(waiting.length)}
            </Fact>
          </div>
        </>
      )}
    </div>
  );
}
