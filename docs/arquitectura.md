# Arquitectura

STR es un solo servicio .NET con PostgreSQL, instalado en un servidor Linux dentro de la planta.
Todo lo externo entra y sale por adaptadores, y ningún evento se procesa dos veces.

```mermaid
flowchart LR
  PLC[PLC Rochin] -->|eventos| APLC[Adaptador PLC]
  SIZER[Sizer 14] <-->|API JSON| ASIZER[Adaptador Sizer]
  subgraph STR[Servidor STR]
    APLC --> INBOX[(Inbox)]
    ASIZER --> INBOX
    INBOX -->|worker| CORE[Núcleo: reglas y estados]
    CORE --> OUTBOX[(Outbox)]
    CORE <--> DB[(PostgreSQL)]
    OUTBOX -->|worker| AERP[Adaptador ERP]
    API[API REST y hub SignalR] <--> CORE
  end
  AERP -->|reintenta| ERP[ERP]
  WEB[Dashboard React] <-->|HTTP y SignalR| API
```

## Proyectos

| Proyecto | Responsabilidad | Depende de |
|---|---|---|
| `Str.Domain` | Entidades y estados | nada |
| `Str.Application` | `TraceabilityService` y los puertos | Domain |
| `Str.Infrastructure` | EF Core, inbox, outbox y sus workers | Application |
| `Str.Integrations.Sizer` | Cliente de la API del Sizer y parseo de eventos | Application |
| `Str.Integrations.Plc` | Contrato del PLC | Application |
| `Str.Integrations.Erp` | Adaptadores de ERP | Application |
| `Str.Api` | Endpoints, SignalR, workers y composición | todos |
| `web` | Dashboard y simulador | API |

Las dependencias apuntan hacia adentro: el dominio y la aplicación no conocen PLC, Sizer ni ERP.

## Recorrido de un evento

1. Un endpoint de `/integrations/...` recibe el mensaje, lo guarda en el inbox con su clave única y responde.
2. `InboxProcessor` toma un mensaje con `FOR UPDATE SKIP LOCKED` y llama al handler de su origen.
3. El handler traduce el mensaje y llama a `TraceabilityService`.
4. El cambio de dominio, el marcado del inbox y el envío pendiente del outbox se confirman en una sola transacción.
5. Después del commit se avisa al dashboard por SignalR.
6. `OutboxDispatcher` entrega al ERP y reintenta con espera creciente si falla.

## Dónde se evitan los duplicados

| Punto | Defensa |
|---|---|
| El PLC o el Sizer reenvían un evento | Clave única en el inbox, `ON CONFLICT DO NOTHING` |
| El mismo pack llega con otro id de evento | Clave `PackComplete:{BatchGuid}:{PackId}` e índice único en `packs` |
| Dos workers toman el mismo mensaje | `FOR UPDATE SKIP LOCKED` |
| Un envío al ERP se repite | Clave de idempotencia única por destino, que viaja en el mensaje |
| Reintento tras un fallo a media operación | Una transacción por evento: se aplica todo o nada |
| El lote ya existe en el Sizer | Se busca por nombre antes de llamar a `ChangeBatch` |

## Red y despliegue

- El servidor de STR, la PC del Sizer y el PLC están en la misma red de planta.
- La API del Sizer no tiene autenticación ni cifrado: no debe quedar expuesta a internet.
- El Sizer llama a STR para entregar eventos, así que necesita alcanzar la dirección del servidor de STR.

Pendiente de definir: usuarios y roles, respaldo si STR cae, y si el dashboard lo sirve la misma API.
