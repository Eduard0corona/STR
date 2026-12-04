import type { ErpState, InboundBin, Lot } from "./api";

// Formatos fijos en español de México: el navegador de planta puede estar en otro idioma, y la interfaz es en español.
const LOCALE = "es-MX";
const timeOnly = new Intl.DateTimeFormat(LOCALE, { hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" });
const dayAndTime = new Intl.DateTimeFormat(LOCALE, {
  day: "numeric",
  month: "short",
  hour: "2-digit",
  minute: "2-digit",
  hourCycle: "h23",
});
const full = new Intl.DateTimeFormat(LOCALE, {
  day: "numeric",
  month: "short",
  year: "numeric",
  hour: "2-digit",
  minute: "2-digit",
  second: "2-digit",
  hourCycle: "h23",
});
const decimal1 = new Intl.NumberFormat(LOCALE, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
const decimal3 = new Intl.NumberFormat(LOCALE, { minimumFractionDigits: 3, maximumFractionDigits: 3 });
const integer = new Intl.NumberFormat(LOCALE);

const sameDay = (a: Date, b: Date) =>
  a.getFullYear() === b.getFullYear() && a.getMonth() === b.getMonth() && a.getDate() === b.getDate();

/** La hora si es de hoy; si no, también el día, porque en planta la página se queda abierta varios días. */
export function when(iso: string | null): string {
  if (!iso) return "";
  const d = new Date(iso);
  return sameDay(d, new Date()) ? timeOnly.format(d) : dayAndTime.format(d);
}

/** Fecha y hora completas, para el detalle de la trazabilidad. */
export const fullDate = (iso: string | null) => (iso ? full.format(new Date(iso)) : "");

export const kg = (n: number | null) => (n === null ? "sin peso" : `${decimal1.format(n)} kg`);

/** Los pesos del Sizer llegan con gramos: se muestran completos para que coincidan con lo que mandó. */
export const kg3 = (n: number) => `${decimal3.format(n)} kg`;

export const count = (n: number) => integer.format(n);

export const LOT_LABEL: Record<Lot["status"], string> = { Pending: "Pendiente", Active: "Activo", Closed: "Cerrado" };

export const BIN_LABEL: Record<InboundBin["status"], string> = {
  Validated: "Validado",
  PendingReview: "En revisión",
  Released: "Liberado",
  Rejected: "Rechazado",
};

export const ERP_LABEL: Record<ErpState, { label: string; cls: string }> = {
  NoPack: { label: "esperando pack", cls: "warn" },
  NoWeight: { label: "sin peso: no se envía", cls: "warn" },
  NotQueued: { label: "no encolado", cls: "bad" },
  Queued: { label: "en cola", cls: "warn" },
  Sent: { label: "enviado", cls: "ok" },
};

/** El JSON tal como llegó o se mandó, con sangría para leerlo; si no es JSON, sin tocar. */
export function pretty(payload: string): string {
  try {
    return JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return payload;
  }
}
