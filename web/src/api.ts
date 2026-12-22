export type Lot = {
  id: number;
  code: string;
  status: "Pending" | "Active" | "Closed";
  sizerBatchId: number | null;
  createdAt: string;
  activatedAt: string | null;
  closedAt: string | null;
};

export type InboundBin = {
  id: number;
  station: string;
  /** El id que el PLC le dio a la lectura (contrato v1); null con el contrato provisional. */
  requestId: string | null;
  lotCode: string;
  status: "Validated" | "PendingReview" | "Released" | "Rejected" | "ReleasedFromCsv";
  reviewReason: string | null;
  netWeightKg: number | null;
  readAt: string;
  reviewedBy: string | null;
};

export type PackLot = { sizerBatchId: number; batchName: string; fruitCount: number; weightKg: number };

export type Pack = {
  id: number;
  sizerPackId: number;
  outletId: number;
  outletName: string;
  productName: string;
  fruitCount: number;
  sizerWeightKg: number;
  receivedAt: string;
  binCode: string | null;
  lots: PackLot[];
};

export type OutboundBin = {
  id: number;
  binCode: string;
  outletId: number;
  netWeightKg: number | null;
  readAt: string;
  packId: number | null;
  erp: ErpStatus;
};

/** Todas las lecturas en revisión, de la más vieja a la más nueva; `bins` trae como máximo las 100 primeras. */
export type PendingReview = { total: number; bins: Omit<InboundBin, "reviewedBy">[] };

/** Un peso de recepción que no quedó en ningún bin. readRequestId: la lectura que dice el PLC (contrato v1). */
/** Una decisión del botón del panel que llegó antes que su lectura y la sigue esperando. */
export type WaitingDecision = {
  id: number;
  station: string;
  readRequestId: string;
  released: boolean;
  operator: string | null;
  decidedAt: string;
};

/** Una decisión del panel con motivo: un bin liberado sin lote registrado, o una decisión que STR ignoró. */
export type NotedDecision = WaitingDecision & { outcome: "Applied" | "Ignored"; note: string };

/** Una lectura que el PLC reenvió desde su CSV: el operador dejó pasar el bin con STR caído (ADR 0023). */
export type CsvRead = {
  id: number;
  station: string;
  requestId: string | null;
  lotCode: string;
  reason: string | null;
  netWeightKg: number | null;
  readAt: string;
};

export type UnlinkedWeight = {
  id: number;
  station: string;
  netWeightKg: number;
  weighedAt: string;
  readRequestId: string | null;
  reason: string;
};

export type OutboxMessage = {
  id: number;
  destination: string;
  messageType: string;
  idempotencyKey: string;
  createdAt: string;
  processedAt: string | null;
  attempts: number;
  lastError: string | null;
  payload: string;
};

export type InboxFailure = { id: number; source: string; eventType: string; attempts: number; lastError: string | null };

export type Overview = {
  lots: Lot[];
  /** Todos los lotes activos, aunque no estén entre los 20 recientes de `lots`. */
  activeLots: Lot[];
  inboundBins: InboundBin[];
  pendingReview: PendingReview;
  /** Los pesos sin lectura que siguen sin ligarse: el total y los 50 más recientes. */
  unlinkedWeights: { total: number; weights: UnlinkedWeight[] };
  /** Las decisiones del botón del panel que esperan su lectura: el total y las 50 más recientes (ADR 0023). */
  waitingDecisions: { total: number; decisions: WaitingDecision[] };
  /** Las 20 decisiones del panel más recientes que STR no aplicó tal como llegaron, con su motivo. */
  notedDecisions: NotedDecision[];
  /** Las lecturas liberadas a mano que llegaron del CSV del PLC: el total, las de 30 días y las 20 más recientes. */
  csvReads: { total: number; last30Days: number; reads: CsvRead[] };
  packs: Pack[];
  outboundBins: OutboundBin[];
  outbox: OutboxMessage[];
  inboxPending: number;
  inboxFailed: InboxFailure[];
};

export type PlcEventBody = {
  eventId: string;
  type: "LotCodeRead" | "InboundBinWeighed" | "OutboundBinWeighed";
  station: string;
  lotCode?: string;
  binCode?: string;
  outletId?: number;
  weightKg?: number;
  occurredAt: string;
};

async function send(url: string, body: unknown): Promise<string> {
  const response = await fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
  let data: Record<string, unknown> = {};
  try {
    data = (await response.json()) as Record<string, unknown>;
  } catch {
    /* respuesta sin cuerpo */
  }
  if (!response.ok) throw new Error(typeof data.error === "string" ? data.error : `Error ${response.status}`);
  if (data.duplicate === true) return "Duplicado: STR ya tenía este evento y lo descartó.";
  return "Enviado.";
}

export async function getOverview(): Promise<Overview> {
  const response = await fetch("/api/overview");
  if (!response.ok) throw new Error(`Error ${response.status} al consultar STR`);
  return (await response.json()) as Overview;
}

export const registerLot = (code: string) => send("/api/lots", { code });
export const releaseBin = (id: number) => send(`/api/inbound-bins/${id}/release`, { user: "operador" });
export const rejectBin = (id: number) => send(`/api/inbound-bins/${id}/reject`, { user: "operador" });
export const sendPlcEvent = (body: PlcEventBody) => send("/integrations/plc/events", body);

// ---------- Contrato v1 del PLC (docs/integraciones/plc-contrato-v1.md), para el simulador ----------

export type PlcReadBody = { requestId: string; station: string; lotCode: string; occurredAt: string; resent?: boolean };
export type PlcWeightBody = {
  requestId: string;
  station: string;
  readRequestId: string;
  netWeightKg: number;
  occurredAt: string;
  resent?: boolean;
};

/** 200: la decisión. 202: STR guardó la lectura pero no alcanzó a decidir; el PLC consulta el estado. */
export type PlcReadReply = {
  requestId: string;
  decision?: "valid" | "review" | "failed";
  lotCode?: string;
  reason?: string | null;
  status?: "pending";
};
export type PlcReadState = "valid" | "review" | "released" | "rejected" | "pending" | "failed";
export type PlcReadStatus = { requestId: string; status: PlcReadState; decidedAt: string | null };
export type PlcWeightReply = { requestId: string; accepted: boolean; duplicate: boolean };

/** Manda un request del contrato v1. Devuelve el cuerpo de un 200 o un 202; un 400, 409 o 503 lanza con su motivo. */
async function sendPlc<T>(url: string, body: unknown): Promise<T> {
  const response = await fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
  let data: unknown = null;
  try {
    data = await response.json();
  } catch {
    /* respuesta sin cuerpo */
  }
  if (!response.ok) {
    const error = (data as { error?: unknown } | null)?.error;
    throw new Error(typeof error === "string" ? `${response.status}: ${error}` : `Error ${response.status}`);
  }
  return data as T;
}

export const sendPlcRead = (body: PlcReadBody) => sendPlc<PlcReadReply>("/integrations/plc/v1/reception/reads", body);

/** La decisión del operador con el botón del panel (ADR 0023). */
export type PlcDecisionBody = {
  requestId: string;
  station: string;
  readRequestId: string;
  decision: "released" | "rejected";
  operator?: string;
  occurredAt: string;
  resent?: boolean;
};

/** Bin de salida del v1: el PLC manda el bin y la salida donde se llenó (M6). */
export type PlcOutboundBinBody = {
  requestId: string;
  station: string;
  outletId: number;
  binCode: string;
  netWeightKg?: number;
  occurredAt: string;
  resent?: boolean;
};

export const sendPlcDecision = (body: PlcDecisionBody) =>
  sendPlc<PlcWeightReply>("/integrations/plc/v1/reception/decisions", body);
export const sendPlcOutboundBin = (body: PlcOutboundBinBody) =>
  sendPlc<PlcWeightReply>("/integrations/plc/v1/outbound-bins", body);
export const sendPlcWeight = (body: PlcWeightBody) =>
  sendPlc<PlcWeightReply>("/integrations/plc/v1/reception/weights", body);
export const getPlcReadStatus = (station: string, requestId: string) =>
  getJson<PlcReadStatus>(
    `/integrations/plc/v1/reception/reads/${encodeURIComponent(station)}/${encodeURIComponent(requestId)}`,
  );

export const simulatePack = (outletId: number, fruitCount: number, weightKg: number) =>
  send("/api/sim/pack-complete", { outletId, fruitCount, weightKg });

// ---------- Trazabilidad ----------

export type ErpState = "NoPack" | "NoWeight" | "NotQueued" | "Queued" | "Sent";
export type ErpStatus = { state: ErpState; attempts: number; sentAt: string | null; lastError: string | null };

export type InboundBinRow = {
  id: number;
  station: string;
  requestId: string | null;
  status: InboundBin["status"];
  netWeightKg: number | null;
  readAt: string;
};

export type InboundSummary = {
  count: number;
  netWeightKg: number;
  firstReadAt: string | null;
  lastReadAt: string | null;
  bins: InboundBinRow[];
};

export type PackInfo = {
  id: number;
  sizerPackId: number;
  outletId: number;
  outletName: string;
  productName: string;
  fruitCount: number;
  sizerWeightKg: number;
  receivedAt: string;
};

export type LotShare = {
  lotCode: string;
  lotId: number | null;
  lotStatus: Lot["status"] | null;
  fruitCount: number;
  weightKg: number;
  inbound: InboundSummary;
};

export type OutboundBinTrace = {
  id: number;
  binCode: string;
  outletId: number;
  netWeightKg: number | null;
  readAt: string;
  erp: ErpStatus;
  pack: PackInfo | null;
  lots: LotShare[];
};

export type BinTrace = { binCode: string; matches: OutboundBinTrace[] };

/** Un hueco en que STR no estuvo corriendo. `clean`: se detuvo; si no, se cayó y `from` es su último latido. */
export type Downtime = { from: string; to: string; clean: boolean };

export type LotTrace = {
  code: string;
  lot: Lot | null;
  inbound: InboundSummary;
  packs: {
    pack: PackInfo;
    fruitCountFromLot: number;
    weightKgFromLot: number;
    outboundBin: { id: number; binCode: string; netWeightKg: number | null; readAt: string; erp: ErpStatus } | null;
  }[];
  totals: { inboundKg: number; packedKg: number; outboundBins: number; sentToErp: number };
  /** Huecos en que STR no corrió mientras el lote estaba en la línea: lo que mandó el PLC en ellos pudo no llegar (pregunta M4). */
  downtime: Downtime[];
};

async function getJson<T>(url: string): Promise<T> {
  const response = await fetch(url);
  let data: unknown = null;
  try {
    data = await response.json();
  } catch {
    /* respuesta sin cuerpo */
  }
  if (!response.ok) {
    const error = (data as { error?: unknown } | null)?.error;
    throw new Error(typeof error === "string" ? error : `Error ${response.status} al consultar STR`);
  }
  return data as T;
}

export const traceOutboundBin = (code: string) =>
  getJson<BinTrace>(`/api/trace/outbound-bin?code=${encodeURIComponent(code)}`);
export const traceLot = (code: string) => getJson<LotTrace>(`/api/trace/lot?code=${encodeURIComponent(code)}`);

// Panel «Eventos del Sizer»: lo que llegó del Sizer, leído del inbox de STR.
export type InboxState = "Pending" | "Retrying" | "Abandoned" | "Processed";
export type PackOutcome = "Registered" | "OutletWithoutBin" | "NotProcessedYet" | "NotRegistered";

export type SizerPackView = {
  packId: number;
  batchGuid: string;
  outletId: number;
  outletName: string;
  productName: string;
  fruitCount: number;
  weightKg: number;
  lots: PackLot[];
  outcome: PackOutcome;
};

export type SizerBatchView = { batchId: number | null; batchGuid: string | null; stage: string | null };

export type SizerEventView = {
  id: number;
  eventType: string;
  sizerEventId: number | null;
  eventTime: string | null;
  receivedAt: string;
  processedAt: string | null;
  attempts: number;
  lastError: string | null;
  state: InboxState;
  pack: SizerPackView | null;
  batch: SizerBatchView | null;
  payload: string;
};

export const getSizerEvents = (type: string) =>
  getJson<SizerEventView[]>(`/api/sizer-events${type ? `?type=${encodeURIComponent(type)}` : ""}`);

// Estado: salud de cada componente, huecos en que STR no corrió y configuración. Lee STR, nunca al Sizer.
export type HealthState = "Ok" | "Warn" | "Bad" | "Off";

export type ComponentHealth = {
  key: string;
  name: string;
  state: HealthState;
  message: string;
  lastActivityAt: string | null;
};

export type ConfigSection = { title: string; items: { key: string; label: string; value: string }[] };

/** El último latido de una estación del PLC en esta corrida de STR. */
export type PlcHeartbeat = { station: string; receivedAt: string };

/** Un request del PLC que STR rechazó (400 o 409). Se guarda en la base: sigue ahí después de reiniciar STR. */
export type PlcRejection = {
  at: string;
  endpoint: string;
  statusCode: number;
  station: string | null;
  requestId: string | null;
  reason: string;
};

export type SystemStatus = {
  checkedAt: string;
  run: { startedAt: string; version: string; environment: string };
  components: ComponentHealth[];
  /** null si la base no respondió: no se sabe si hubo huecos. */
  downtime: Downtime[] | null;
  config: ConfigSection[];
  /** Vacío hasta que llega el primer latido; se vacía al reiniciar STR. */
  plcHeartbeats: PlcHeartbeat[];
  /** Los 20 más recientes, también de antes del último arranque. null si la base no respondió. */
  plcRejections: PlcRejection[] | null;
};

export const getStatus = () => getJson<SystemStatus>("/api/status");

/**
 * Deja de vigilar el latido de una estación. Si STR ya no la tenía, el resultado es el mismo: no se marca como error.
 * La estación va en la consulta: en la ruta, «.» y «..» (que PlcIds acepta) llevarían el request a otra ruta.
 */
export async function forgetPlcStation(station: string): Promise<void> {
  const response = await fetch(`/api/plc/heartbeats?station=${encodeURIComponent(station)}`, { method: "DELETE" });
  if (response.ok) return;
  let data: Record<string, unknown> = {};
  try {
    data = (await response.json()) as Record<string, unknown>;
  } catch {
    /* respuesta sin cuerpo, como el 404 de una ruta que no existe */
  }
  // Solo el 404 del endpoint dice que la estación ya no estaba; cualquier otro es un error.
  if (response.status === 404 && data.missing === true) return;
  throw new Error(typeof data.error === "string" ? data.error : `Error ${response.status} al quitar la estación`);
}
