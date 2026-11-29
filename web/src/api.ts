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
  lotCode: string;
  status: "Validated" | "PendingReview" | "Released" | "Rejected";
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
  erpQueuedAt: string | null;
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
  inboundBins: InboundBin[];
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
export const simulatePack = (outletId: number, fruitCount: number, weightKg: number) =>
  send("/api/sim/pack-complete", { outletId, fruitCount, weightKg });
