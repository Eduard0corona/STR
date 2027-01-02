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
export type PendingReview = {
  total: number;
  /** `lotStatus`: cómo está el lote ahora; null, sin registrar. El motivo es de cuando se leyó el bin. */
  bins: (Omit<InboundBin, "reviewedBy"> & { lotStatus: Lot["status"] | null })[];
};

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

/** Un error de STR con su código HTTP y, si STR lo dio, la lista de motivos (contraseña rechazada, rol desconocido). */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly errors: string[] = [],
    readonly body: unknown = null,
  ) {
    super(message);
  }
}

let onUnauthorized: () => void = () => {};
let onForbidden: () => void = () => {};

/** La sesión registra aquí qué hacer cuando STR contesta 401: volver al inicio de sesión. */
export function setUnauthorizedHandler(handler: () => void) {
  onUnauthorized = handler;
}

/**
 * Y cuando contesta 403: los roles pudieron cambiar, o un administrador le dio una contraseña temporal, con la sesión
 * abierta. La sesión vuelve a preguntar quién es, y el dashboard muestra las pestañas o la pantalla que tocan.
 */
export function setForbiddenHandler(handler: () => void) {
  onForbidden = handler;
}

export type RequestOptions = {
  method?: "GET" | "POST" | "PUT" | "DELETE";
  body?: unknown;
  /** Un refresco automático: no cuenta como uso, así la sesión se cierra a los 30 minutos aunque la pestaña siga abierta. */
  background?: boolean;
  /** La respuesta como texto, no como JSON. */
  text?: boolean;
};

/**
 * Toda llamada del dashboard a /api y /auth. Lo que cambia algo lleva X-STR-Request (contra CSRF); un 401 manda al
 * inicio de sesión. Un error lanza ApiError con el mensaje de STR.
 */
export async function request<T>(url: string, opts: RequestOptions = {}): Promise<T> {
  const method = opts.method ?? (opts.body === undefined ? "GET" : "POST");
  const headers: Record<string, string> = {};
  if (opts.body !== undefined) headers["Content-Type"] = "application/json";
  if (method !== "GET") headers["X-STR-Request"] = "1";
  if (opts.background) headers["X-STR-Background"] = "1";
  const response = await fetch(url, {
    method,
    headers,
    body: opts.body === undefined ? undefined : JSON.stringify(opts.body),
    credentials: "same-origin",
  });
  if (response.ok && opts.text) return (await response.text()) as T;
  let data: unknown = null;
  try {
    data = await response.json();
  } catch {
    /* respuesta sin cuerpo */
  }
  if (!response.ok) {
    // /auth/login contesta 401 a una contraseña mala: eso no es una sesión vencida.
    if (response.status === 401 && !url.startsWith("/auth/login")) onUnauthorized();
    if (response.status === 403) onForbidden();
    const d = (data ?? {}) as { error?: unknown; errors?: unknown };
    const errors = Array.isArray(d.errors) ? d.errors.filter((e): e is string => typeof e === "string") : [];
    const message =
      typeof d.error === "string"
        ? d.error
        : errors.length > 0
          ? errors.join(" ")
          : response.status === 403
            ? "No tienes permiso para esto."
            : `Error ${response.status} al consultar STR`;
    throw new ApiError(message, response.status, errors, data);
  }
  return data as T;
}

async function send(url: string, body: unknown): Promise<string> {
  const data = (await request<Record<string, unknown> | null>(url, { body })) ?? {};
  if (data.duplicate === true) return "Duplicado: STR ya tenía este evento y lo descartó.";
  return "Enviado.";
}

/** El nombre de la planta (Plant:Name); vacío, sin configurar. No pide sesión. */
export const getPlantName = () => request<{ name: string }>("/api/plant", { background: true }).then((p) => p.name);

export const getOverview = (background = false) => request<Overview>("/api/overview", { background });

/** Lo que quedó en la base: si se creó y en qué estado está, aunque el lote no esté entre los 20 del overview. */
export type RegisteredLot = { ok: true; created: boolean; code: string; status: Lot["status"] };
export const registerLotDetailed = (code: string) =>
  request<RegisteredLot>("/api/lots", { body: { code } });
export const registerLot = (code: string) => send("/api/lots", { code });
/** El paso 0 del Simulador: el mismo registro, para Soporte y Admin con el interruptor encendido (ADR 0026). */
export const simulateRegisterLot = (code: string) => send("/api/sim/lots", { code });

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

/**
 * Manda un paso del Simulador: el contrato v1 por /api/sim, con la sesión, a nombre de quien la inició. La estación la
 * pone el servidor («simulador» o «simulador-salida»). Devuelve el cuerpo de un 200 o un 202; lo demás lanza con su motivo.
 */
const sendPlc = <T,>(url: string, body: unknown) => request<T>(url, { body });

export const sendPlcRead = (body: PlcReadBody) => sendPlc<PlcReadReply>("/api/sim/plc/v1/reception/reads", body);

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
  sendPlc<PlcWeightReply>("/api/sim/plc/v1/reception/decisions", body);
export const sendPlcOutboundBin = (body: PlcOutboundBinBody) =>
  sendPlc<PlcWeightReply>("/api/sim/plc/v1/outbound-bins", body);
export const sendPlcWeight = (body: PlcWeightBody) =>
  sendPlc<PlcWeightReply>("/api/sim/plc/v1/reception/weights", body);
export const getPlcReadStatus = (requestId: string) =>
  request<PlcReadStatus>(`/api/sim/plc/v1/reception/reads/${encodeURIComponent(requestId)}`);

export const simulatePack = (outletId: number, fruitCount: number, weightKg: number) =>
  send("/api/sim/pack-complete", { outletId, fruitCount, weightKg });

// ---------- Trazabilidad ----------

export type ErpState = "NoPack" | "NoWeight" | "NotQueued" | "LogOnly" | "Queued" | "Sent";
export type ErpStatus = { state: ErpState; attempts: number; sentAt: string | null; lastError: string | null };

export type InboundBinRow = {
  id: number;
  station: string;
  requestId: string | null;
  status: InboundBin["status"];
  netWeightKg: number | null;
  readAt: string;
};

/** count y bins: todas las lecturas; enteredCount y netWeightKg: solo las que entraron a la línea. */
export type InboundSummary = {
  count: number;
  enteredCount: number;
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

const getJson = <T,>(url: string, background = false) => request<T>(url, { background });

export const traceOutboundBin = (code: string) =>
  getJson<BinTrace>(`/api/trace/outbound-bin?code=${encodeURIComponent(code)}`);
export const traceLot = (code: string) => getJson<LotTrace>(`/api/trace/lot?code=${encodeURIComponent(code)}`);

// ---------- Resumen del día ----------

/** Un lote con actividad en el día; sus totales son de todo el lote. status null: no está registrado en STR. */
export type DayLot = { code: string; status: Lot["status"] | null; totals: LotTrace["totals"] };

export type DaySummary = {
  day: {
    inboundBins: number;
    inboundKg: number;
    inboundWithoutWeight: number;
    packs: number;
    packedKg: number;
    outboundBins: number;
    sentToErp: number;
    /** Puede ser mayor que `lots`, que trae los 50 primeros. */
    lotCount: number;
    lots: DayLot[];
    downtime: LotTrace["downtime"];
  };
  /** false mientras los envíos solo se escriben en el log de STR (E10). */
  erpConnected: boolean;
};
export const getDaySummary = (from: Date, to: Date, background = false) =>
  request<DaySummary>(`/api/summary/day?from=${from.toISOString()}&to=${to.toISOString()}`, { background });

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

export const getSizerEvents = (type: string, background = false) =>
  getJson<SizerEventView[]>(`/api/sizer-events${type ? `?type=${encodeURIComponent(type)}` : ""}`, background);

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

export const getStatus = (background = false) => getJson<SystemStatus>("/api/status", background);

/**
 * Deja de vigilar el latido de una estación. Si STR ya no la tenía, el resultado es el mismo: no se marca como error.
 * La estación va en la consulta: en la ruta, «.» y «..» (que PlcIds acepta) llevarían el request a otra ruta.
 */
export async function forgetPlcStation(station: string): Promise<void> {
  try {
    await request<unknown>(`/api/plc/heartbeats?station=${encodeURIComponent(station)}`, { method: "DELETE" });
  } catch (e) {
    // Solo el 404 del endpoint dice que la estación ya no estaba; cualquier otro es un error.
    if (e instanceof ApiError && e.status === 404 && (e.body as { missing?: unknown } | null)?.missing === true) return;
    throw e;
  }
}

export const getDiagnostics = () => request<string>("/api/diagnostics", { text: true });

// ---------- Sesión (/auth) ----------

export type DeviceInfo = { id: number; name: string; views: ScreenView[] };
export type Me = {
  userName: string;
  displayName: string;
  roles: string[];
  mustChangePassword: boolean;
  device: DeviceInfo | null;
  simulatorEnabled: boolean;
};

export const getMe = () => request<Me>("/auth/me");
export const login = (userName: string, password: string) =>
  request<Me>("/auth/login", { body: { userName, password } });
export const logout = () => request<null>("/auth/logout", { method: "POST" });
export const changePassword = (current: string, next: string) =>
  request<null>("/auth/password", { body: { current, new: next } });

// ---------- Usuarios (Admin) ----------

export const ROLES = ["Operador", "Supervisor", "Calidad", "Duenos", "Soporte", "Admin"] as const;
export type Role = (typeof ROLES)[number];

export type UserRow = {
  id: number;
  userName: string;
  displayName: string;
  roles: string[];
  isActive: boolean;
  hasPin: boolean;
  lockedUntil: string | null;
};

export const listUsers = () => request<UserRow[]>("/api/admin/users");
export const createUser = (body: { userName: string; displayName: string; roles: string[]; temporaryPassword: string }) =>
  request<{ id: number }>("/api/admin/users", { body });
export const setUserRoles = (id: number, roles: string[]) =>
  request<null>(`/api/admin/users/${id}/roles`, { method: "PUT", body: { roles } });
export const resetUserPassword = (id: number, temporaryPassword: string) =>
  request<null>(`/api/admin/users/${id}/password`, { body: { temporaryPassword } });
export const setUserActive = (id: number, active: boolean) =>
  request<null>(`/api/admin/users/${id}/${active ? "activate" : "deactivate"}`, { method: "POST" });

// ---------- Pantallas registradas (Admin, ADR 0024) ----------

export type ScreenView = "operacion" | "salud";
export const SCREEN_VIEWS: { id: ScreenView; label: string }[] = [
  { id: "operacion", label: "Operación" },
  { id: "salud", label: "Salud" },
];

export type DeviceRow = {
  id: number;
  name: string;
  views: ScreenView[];
  createdBy: string;
  createdAt: string;
  revokedAt: string | null;
  revokedBy: string | null;
};

export const listDevices = () => request<DeviceRow[]>("/api/admin/devices");
export const createDevice = (name: string, views: ScreenView[]) =>
  request<DeviceRow>("/api/admin/devices", { body: { name, views } });
export const revokeDevice = (id: number) => request<null>(`/api/admin/devices/${id}/revoke`, { method: "POST" });
export const registerThisBrowser = (id: number) =>
  request<Me>(`/api/admin/devices/${id}/register-this`, { method: "POST" });

/** Solo el color de cada componente: lo que ve una pantalla de salud. */
export type HealthColor = { key: string; name: string; state: HealthState };
export type HealthOnly = { checkedAt: string; components: HealthColor[] };
export const getHealth = (background = false) => request<HealthOnly>("/api/health", { background });

// ---------- Bitácora ----------

export type AuditRow = {
  id: number;
  at: string;
  userName: string | null;
  device: string | null;
  action: string;
  target: string | null;
  result: string;
  ip: string | null;
  detail: string | null;
};

export type AuditFilter = { user?: string; action?: string; from?: string; to?: string; limit?: number };

export function queryAudit(filter: AuditFilter) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(filter)) if (v !== undefined && v !== "") q.set(k, String(v));
  // toString y no q.size: size no existe en navegadores de antes de 2023, y ahí el filtro se perdía sin aviso.
  const query = q.toString();
  return request<AuditRow[]>(`/api/audit${query ? `?${query}` : ""}`);
}
