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
    S->>Z: Activa el lote (ChangeBatch)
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

Un pack puede traer fruta de más de un lote justo después de un corte.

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

## Estados

| Entidad | Estados |
|---|---|
| Lote | Pendiente → Activo → Cerrado. Un lote cerrado se reabre si un operador libera un bin suyo. |
| Bin de entrada | Validado, o En revisión → Liberado o Rechazado. |
| Bin de salida | Sin pack → Ligado → Encolado al ERP. |
