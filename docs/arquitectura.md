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
| `Str.Infrastructure` | EF Core y migraciones, inbox, outbox y sus workers, registro de corridas de STR | Application |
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
| Un evento de lote llega por callback y por `GetEvents` | Clave `{EventName}:{Id}:{BatchGuid}` (con `Stage` en `BatchStageChanged`), que no depende de la hora ([ADR 0014](decisiones/0014-llamadas-y-claves-del-sizer.md)) |
| Dos workers toman el mismo mensaje | `FOR UPDATE SKIP LOCKED` |
| Un envío al ERP se repite | Clave de idempotencia única por destino, que viaja en el mensaje |
| Reintento tras un fallo a media operación | Una transacción por evento: se aplica todo o nada |
| El lote ya existe en el Sizer | Se busca por nombre antes de llamar a `ChangeBatch` |

## Fallas y reintentos

| Caso | Qué pasa |
|---|---|
| Falla el handler de un mensaje del inbox | Se deshace todo y se cuenta un intento. Se reintenta a los 2 s; tras 10 intentos queda fuera de la cola y aparece en el dashboard (vista «Técnico», «Eventos que no se pudieron procesar»). Todavía no se puede reprocesar desde ahí. |
| Falla un envío al ERP | Se cuenta un intento y se espera 5 s, 10 s, 20 s… hasta 10 min. Nunca se abandona. |
| Una llamada vence por timeout (Sizer, ERP) | Cuenta como falla, igual que cualquier otro error. |
| STR se apaga a mitad de un mensaje | Se deshace sin contar intento y se retoma al arrancar. |
| Falla el aviso a SignalR | Se registra y el mensaje ya quedó procesado. Un aviso de cambio se recupera con el siguiente aviso o al reconectar. Un aviso `warning` (peso sin lectura) no: no está en `/api/overview` ni en el log, y solo queda el evento crudo en `inbox_messages`. |

Detalle en [ADR 0010](decisiones/0010-reintentos-y-fallas.md).

## Red y despliegue

- El servidor de STR, la PC del Sizer y el PLC están en la misma red de planta.
- La API del Sizer no tiene autenticación ni cifrado: no debe quedar expuesta a internet.
- El Sizer llama a STR para entregar eventos, así que necesita alcanzar la dirección del servidor de STR.
- Las migraciones de la base se aplican antes de desplegar cada versión, y si falta alguna, la API no arranca
  ([README, «Migraciones»](../README.md#migraciones), [ADR 0009](decisiones/0009-migraciones-antes-de-desplegar.md)).

- En planta, STR corre como servicio de systemd y la misma API sirve el dashboard compilado; la base se respalda a
  diario ([despliegue.md](despliegue.md), [ADR 0015](decisiones/0015-despliegue-en-planta.md)).

Pendiente de definir: usuarios y roles, y qué pasa si STR cae (si hace falta un servidor de respaldo).
