import type { ErpState, HealthState, InboundBin, Lot } from "./api";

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

const hourAndMinute = new Intl.DateTimeFormat(LOCALE, { hour: "2-digit", minute: "2-digit", hourCycle: "h23" });
/** El reloj de una pantalla de la línea. */
export const clock = (d: Date) => hourAndMinute.format(d);

const longDay = new Intl.DateTimeFormat(LOCALE, { weekday: "long", day: "numeric", month: "long", year: "numeric" });
/** «Hoy, jueves, 31 de diciembre de 2026»; otro día, sin el «Hoy». */
export function dayName(d: Date): string {
  const name = longDay.format(d);
  return sameDay(d, new Date()) ? `Hoy, ${name}` : name[0].toUpperCase() + name.slice(1);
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
  ReleasedFromCsv: "Liberado a mano (CSV)",
};

export const ERP_LABEL: Record<ErpState, { label: string; cls: string }> = {
  NoPack: { label: "esperando pack", cls: "warn" },
  NoWeight: { label: "sin peso: no se envía", cls: "warn" },
  NotQueued: { label: "no encolado", cls: "bad" },
  // Gris y no ámbar: mientras no haya ERP les pasa a todos los bins, y no hay nada que atender en la línea.
  LogOnly: { label: "sin ERP conectado", cls: "" },
  Queued: { label: "en cola", cls: "warn" },
  Sent: { label: "enviado", cls: "ok" },
};

/** Los roles como se escriben; el nombre interno va sin ñ ni acentos. */
export const ROLE_LABEL: Record<string, string> = {
  Operador: "Operador",
  Supervisor: "Supervisor",
  Calidad: "Calidad",
  Duenos: "Dueños",
  Soporte: "Soporte",
  Admin: "Administrador",
};

/** El JSON tal como llegó o se mandó, con sangría para leerlo; si no es JSON, sin tocar. */
export function pretty(payload: string): string {
  try {
    return JSON.stringify(JSON.parse(payload), null, 2);
  } catch {
    return payload;
  }
}

/** Cuánto duró un periodo, redondeado a lo que importa en planta: minutos, horas o días. */
export function duration(fromIso: string, toIso: string): string {
  const minutes = Math.max(0, Math.round((new Date(toIso).getTime() - new Date(fromIso).getTime()) / 60000));
  if (minutes < 1) return "menos de 1 min";
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return minutes % 60 === 0 ? `${hours} h` : `${hours} h ${minutes % 60} min`;
  const days = Math.floor(hours / 24);
  return hours % 24 === 0 ? `${days} d` : `${days} d ${hours % 24} h`;
}

export const HEALTH_LABEL: Record<HealthState, { label: string; cls: string }> = {
  Ok: { label: "bien", cls: "ok" },
  Warn: { label: "atención", cls: "warn" },
  Bad: { label: "falla", cls: "bad" },
  // Gris casi siempre es que no hay de dónde saberlo (la base no responde, el PLC o el ERP todavía sin actividad), no
  // que el equipo esté apagado: «apagado» mandaría a revisar un equipo que puede estar trabajando. El mensaje dice cuál.
  Off: { label: "sin datos", cls: "" },
};
