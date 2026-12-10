# 0017. Recuperar del Sizer aunque el callback no haya llegado nunca

**Estado:** aceptada (10 de diciembre de 2026).

## Contexto
En la prueba en planta del 8 de diciembre de 2026, STR se suscribió al Sizer sin errores, pero la vista Técnico se
quedó vacía. Había dos causas: el firewall de la laptop no dejaba entrar al Sizer y `Sizer:CallbackUrl` seguía en
`localhost`, el valor del repositorio, así que el Sizer se mandaba los eventos a sí mismo.

La recuperación tampoco ayudaba. Pedía con `GetEvents` desde el último evento del inbox, y sin ningún evento no tenía
desde dónde pedir: hasta que llegara el primero por el callback, no entraba nada. El Sizer acepta la suscripción con
cualquier dirección, así que tampoco fallaba nada que lo delatara.

## Decisión
- **Punto de partida en la primera suscripción.** Si el inbox no tiene eventos de un tipo y no hay punto de partida
  guardado, STR guarda el último id del Sizer en `inbox_recovery_starts` antes de suscribirse. Mientras no llegue
  ningún evento de ese tipo, la recuperación pide desde ahí. En cuanto llega uno, sigue desde el último recibido,
  como antes.
- **Sin historial.** El evento del punto de partida y los anteriores pasaron antes de la suscripción: ligarlos
  crearía packs que ya no esperan ningún bin. Se descartan por id, porque no se sabe si `GetEvents` incluye sus
  extremos (T2). Si el Sizer reinició su numeración después del punto de partida, todo lo que llega es nuevo.
- **Un id negativo es «sin eventos».** Si el Sizer todavía no tiene eventos de un tipo y responde un id negativo, el
  punto de partida queda en 0 y la recuperación no pide nada: no es un reinicio de la numeración.
- **Uno por origen y tipo de evento.** La llave de la tabla es la pareja y solo cuenta el primero
  (`ON CONFLICT DO NOTHING`).
- **Va antes de suscribirse:** lo que pase entre los dos pasos lo trae la recuperación aunque el callback no llegue.
  Cuesta una llamada más por evento, solo en la primera sincronización de una instalación nueva, y pasa por
  `SizerCallGate` como las demás.
- Con el callback bloqueado, los eventos entran cada `Sizer:ResubscribeMinutes` por la recuperación, y la vista
  Técnico avisa que solo llegan por ahí (ADR 0016).
- **`CallbackUrl` en localhost con el Sizer en otra máquina:** el Sizer sale en rojo en la vista Técnico, con la
  dirección que hay que poner, y queda un aviso en el log al arrancar. STR se suscribe igual. Si el Sizer también
  está en esta máquina, como un simulador local, no avisa.

## Alternativas descartadas
- **Pedir desde 0 la primera vez:** traería todo el historial del Sizer, con packs viejos que se ligarían con bins
  nuevos.
- **Guardar el punto de partida en memoria:** si STR se reinicia antes de recibir el primer evento, se pierde lo que
  pasó entre una corrida y otra.
- **No arrancar con la `CallbackUrl` en localhost:** STR no ve todas las rutas de la red. Un aviso basta, y la vista
  Técnico lo deja en rojo.

## Consecuencias
- Una migración nueva: la tabla `inbox_recovery_starts`.
- Una instalación que ya tiene eventos en el inbox no cambia: el inbox da el cursor.
- Los eventos que el Sizer generó justo antes de guardar el punto de partida no entran si el callback no los
  entregó: pasaron antes de la suscripción.
- El límite de la numeración reiniciada con STR caído (`docs/integraciones/sizer.md`) también vale para el punto de
  partida.
- Restaurar un respaldo sigue sin ser seguro con la suscripción encendida (`docs/despliegue.md`, «Respaldos»). Un
  respaldo sin eventos de un tipo, pero con punto de partida, también recupera desde ahí.
