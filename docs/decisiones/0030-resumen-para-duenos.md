# 0030. Un resumen del día para los dueños

Fecha: 31 de diciembre de 2026. Estado: aceptada y construida como primera versión. Las cifras faltan por confirmar con los
dueños.

## Contexto

El rol Dueños entraba a Operación, la pantalla de la línea. No había un total del día ni por lote, y para saber algo hacía
falta conocer un código y buscarlo en Trazabilidad.

## Decisión

- **Una vista «Resumen», la primera del rol Dueños** (política `Summary`): kilos que entraron, kilos empacados, bins de
  salida, bins detenidos en ese momento y los lotes con actividad. Se puede ir a los días anteriores y buscar un código.
- **Las cifras las eligió el usuario** (31 de diciembre de 2026) para que los dueños opinen sobre algo real.
- **El día lo manda el navegador** (`from` y `to`), que sabe a qué hora empieza en la planta: el servidor puede estar en
  UTC. `GET /api/summary/day` acepta 25 horas como máximo, por el día en que cambia el horario.
- **Arriba, lo del día; en cada lote, su total.** La fruta puede entrar un día y empacarse al siguiente, así que comparar
  lo empacado con lo que entró el mismo día daría hasta más de 100 %. Por lote sí se comparan, con todo lo del lote.
- **Los totales de un lote salen de la misma consulta que Trazabilidad** (`LotAsync`): no hay dos cuentas que puedan no
  coincidir.
- **No se habla de merma.** La diferencia entre lo que entró y lo empacado incluye fruta que sigue en la línea, y los dos
  pesos vienen de básculas distintas.
- **El ERP no se da por conectado.** Con el destino `log` los envíos solo se escriben en el log, así que el resumen dice
  que el ERP no está conectado en lugar de contar envíos (E10). Al conectarlo, solo cuentan los envíos a ese destino: los
  bins de antes salen como «sin llegar al ERP», porque no están ahí. Trazabilidad todavía dice «enviado» de ellos, con
  cualquier destino.
- **Se actualiza cada minuto**, no con cada aviso del tiempo real: en la línea llegan varios por minuto.
- **Índices por fecha** en `inbound_bins`, `packs` y `outbound_bins` (migración `AddDayIndexes`).

## Consecuencias

- Un pack cuenta en el día en que STR lo recibió, no en el que se completó: uno recuperado después de una caída cuenta en
  el día de la recuperación. Si STR no corrió en parte del día, el resumen lo avisa.
- Un bin sin peso no suma, y se dice cuántos son. Un bin que entró sin código (del CSV) suma en el día y no es de ningún
  lote.
- Se muestran 50 lotes como máximo, con los activos primero, y se dice si hay más.
- Un usuario con varios roles que incluyan Dueños entra también al Resumen.
