# 0013. Consultas de trazabilidad

**Estado:** aceptada (3 de diciembre de 2026)

## Contexto
STR ya guardaba todo lo necesario para rastrear la fruta (lecturas y pesos de entrada, packs del Sizer con su
desglose por lote, bins de salida y envíos al ERP), pero no había forma de consultarlo: el dashboard solo mostraba lo
más reciente. Ante una queja o un retiro de producto hay que contestar dos preguntas: de qué lotes vino un bin de
salida, y adónde fue la fruta de un lote y si llegó al ERP.

En la línea la fruta de varios bins de entrada se vuelca y se mezcla antes del Sizer. El Sizer reporta por pack
cuánta fruta trae de cada lote, no de qué bin de entrada salió.

## Decisión
- Dos consultas de solo lectura, en `TraceabilityQueries` (Infrastructure, porque leen con EF Core y no cambian el
  dominio): `GET /api/trace/outbound-bin?code=` y `GET /api/trace/lot?code=`. El código va en la query string porque
  un código de lote puede traer `/`.
- **La trazabilidad es por lote, no por bin de entrada.** De un bin de salida se muestran los lotes de su pack, con
  frutas y peso de cada uno, y los bins de entrada de esos lotes como contexto. No se dice que un bin de salida trae
  fruta de un bin de entrada concreto, porque eso no se sabe.
- **Un pack se atribuye a un lote con la misma regla que el envío al ERP** (`TraceabilityService.QueueErpAsync`):
  primero por el id del lote en el Sizer y, si ningún lote de STR tiene ese id, por el nombre que trae el Sizer. Así
  lo que muestra la consulta coincide con el `lotCode` que se mandó. Una prueba lo comprueba contra el payload.
- De un lote se muestran solo las partes de cada pack que son suyas: si un pack trae fruta de dos lotes, cada lote ve
  su peso y su conteo, no el del pack completo.
- Un código que no está registrado en STR también se puede consultar: aparecen sus lecturas en revisión o rechazadas
  y los packs del Sizer con ese nombre.
- Si un código de bin de salida se repite, se devuelven todos los bins, del más reciente al más viejo. Si los bins se
  reutilizan con el mismo código sigue abierto (E6).
- El estado del envío al ERP se lee del outbox por la clave de idempotencia del bin (`ErpMessages.KeyFor`), que
  ahora comparten el servicio y la consulta: esperando pack, sin peso (no se envía), en cola (con intentos y último
  error) o enviado. Con varios destinos cuenta como enviado cuando todos llegaron.
- *Cambio del 31 de diciembre de 2026:* el destino `log` no es un ERP. Un bin cuyo mensaje solo se escribió en el log de
  STR sale como «sin ERP conectado» (`ErpState.LogOnly`) y no cuenta como enviado, tampoco después de conectar un ERP.
  Antes decía «enviado».

## Consecuencias
- El peso de entrada de un lote hereda el defecto conocido del peso (README, «Pendientes»): si un peso cayó en la
  lectura equivocada, la suma por lote puede salir mal cuando esa lectura es de otro lote.
- La consulta no guarda nada ni toca el Sizer, el PLC o el ERP.
- Si cambia la regla del payload al ERP, hay que cambiar la consulta en el mismo commit; la prueba
  `A_pack_is_attributed_to_a_lot_with_the_same_rule_as_the_erp_payload` falla si se separan.
- Falta exportar el resultado (PDF o CSV) y buscar por fecha o por producto. Se agregan cuando la planta diga qué
  reporte necesita.
