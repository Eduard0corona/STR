# Flujo de trazabilidad

STR no mueve fruta ni bins. Recibe eventos del PLC Rochin y del Sizer, los registra una sola vez,
liga cada bin con su lote y manda el resultado al ERP.

Línea: recepción → pesador de bins → volcador → mesas de rodillos → criba → cepilladoras → Sizer →
bin fillers → transportadores de cadena → pesador de bins → salida.

Los pasos marcados con (?) dependen de respuestas pendientes; ver [preguntas-abiertas.md](preguntas-abiertas.md).

## Etapa 1. Entrada

```mermaid
sequenceDiagram
  participant L as Línea
  participant P as PLC Rochin
  participant S as STR
  participant Z as Sizer
  participant O as Operador
  L->>P: Llega un bin del lote
  P->>S: Código leído (?)
  S->>S: Guarda en inbox, descarta repetidos
  alt Lote válido (?)
    S->>S: Valida el bin y activa el lote
    opt ActivateBatchesInSizer encendida
      S->>Z: Activa el lote (ChangeBatch)
    end
  else Lote inválido
    S->>O: Bin en revisión
    O->>S: Libera o rechaza (?)
  end
  P->>S: Peso neto del bin
  L->>L: Volcado de los bins del lote
  L->>Z: Pelota azul
  Z->>S: BatchChange
  S->>S: Cierra el lote anterior
```

- STR solo escribe en el Sizer si `Traceability:ActivateBatchesInSizer` está encendida; viene apagada. Antes de
  `ChangeBatch` busca el lote por nombre en `GetCurrentBatches` y, si ya existe, lo reutiliza.
- STR solo activa lotes en el Sizer: nunca los cierra ahí ni llama a `FinishBatch`. «Cerrar el lote» es solo en la
  base de STR, al llegar `BatchChange`.
- `BatchChange` solo cierra lotes cuando STR conoce el id del lote en el Sizer, es decir, cuando lo activó con esa
  bandera encendida. Con la bandera apagada, como en la simulación, los lotes no se cierran solos.
- Cierra solo los lotes activos que STR activó antes que el suyo, en el orden en que los activó (`lots.activation_order`,
  una secuencia de la base) y no por la hora del PLC, que puede ir al revés con dos estaciones de relojes distintos. El
  `BatchChange` llega unos 2 minutos después de `ChangeBatch`, cuando la fruta pasa al pesaje, y en ese tiempo ya pudo
  leerse el primer bin del lote siguiente: cerrarlo mandaría sus bins a revisión con «Lote ya cerrado».
- **Probado a mano con el simulador, no desde STR.** El 3 de diciembre de 2026 se llamó a `ChangeBatch` directo
  ([pruebas/2026-12-03-simulador-sizer](pruebas/2026-12-03-simulador-sizer/README.md)): acepta solo el nombre (T4),
  responde el id del lote nuevo y el `BatchChange` siguiente trae ese mismo id. `GetCurrentBatches` responde una
  lista de lotes con `Id`, `Guid` y `Name`. Las dos formas coinciden con lo que lee `SizerHttpGateway`. Sigue sin
  probar la activación desde STR con la bandera encendida. Además, 7 segundos después de `ChangeBatch` el lote nuevo
  todavía no aparecía en `GetCurrentBatches` (ver [integraciones/sizer.md](integraciones/sizer.md), «Activación»).
- El peso no se liga a su propia lectura: va a la lectura validada o liberada más antigua sin peso de la estación.
  Con un bin en revisión puede caer en otro bin. Es un defecto conocido (README, «Pendientes») que depende de M5.

## Etapa 2. Clasificado y llenado

```mermaid
sequenceDiagram
  participant Z as Sizer
  participant S as STR
  participant D as Dashboard
  Z->>Z: Clasifica y llena un bin por salida
  Z->>S: PackComplete (salida, lotes, conteo, peso)
  S->>S: Descarta repetidos por BatchGuid + PackId
  S->>S: Registra el pack con su desglose por lote
  S->>D: Aviso en tiempo real
```

Un pack puede traer fruta de más de un lote justo después de un corte. Los packs de salidas que no están en
`Traceability:BinOutletIds` se ignoran; con la lista vacía cuentan todas.

## Etapa 3. Salida

```mermaid
sequenceDiagram
  participant P as PLC Rochin
  participant S as STR
  participant E as ERP
  P->>S: Código del bin, peso neto y salida (?)
  S->>S: Guarda en inbox, descarta repetidos
  S->>S: Liga el bin con el pack más antiguo de esa salida (?)
  S->>S: Encola el envío en outbox, misma transacción
  S->>E: Bin con código, lotes y peso (?)
```

Si el bin llega antes que el `PackComplete`, queda esperando y se liga cuando llega el pack.
Si llega sin peso, se liga con su pack pero no se envía al ERP.

## Consultar la trazabilidad

La vista «Trazabilidad» del dashboard busca por bin de salida o por lote
([ADR 0013](decisiones/0013-consultas-de-trazabilidad.md)):

- **Bin de salida:** su pack, los lotes del pack con frutas y peso de cada uno, los bins de entrada de esos lotes y
  si el envío al ERP salió.
- **Lote:** sus bins de entrada, la parte de cada pack que es suya, a qué bin de salida fue y cuántos llegaron al ERP.

La fruta se mezcla después del volcador, así que se sabe de qué lotes vino un bin de salida, no de qué bins de entrada.

## Estados

| Entidad | Estados |
|---|---|
| Lote | Pendiente → Activo → Cerrado. Un lote cerrado se reabre si un operador libera un bin suyo; con `ActivateBatchesInSizer` encendida, eso lo vuelve a activar en el Sizer y desplaza al lote que corría (pendiente, ver [integraciones/sizer.md](integraciones/sizer.md)). Liberar un bin de un lote no registrado crea el lote. |
| Bin de entrada | Validado, o En revisión → Liberado o Rechazado. |
| Bin de salida | Sin pack → Ligado → Encolado al ERP (solo si trae peso). |
