# 0017. Cursor propio de la recuperación del Sizer

**Estado:** aceptada (10 de diciembre de 2026).

## Contexto
En la prueba en planta del 8 de diciembre de 2026, STR se suscribió al Sizer sin errores, pero la vista Técnico se
quedó vacía. Había dos causas: el firewall de la laptop no dejaba entrar al Sizer y `Sizer:CallbackUrl` seguía en
`localhost`, el valor del repositorio, así que el Sizer se mandaba los eventos a sí mismo.

La recuperación tampoco ayudaba. Su cursor era el último evento recibido en el inbox:
- **Sin ningún evento,** no tenía desde dónde pedir. Con el callback bloqueado no entraba nada.
- **Con un solo evento del callback,** el cursor brincaba por encima de los que faltaban. Por ejemplo, con el callback
  bloqueado la recuperación llega al 3; al abrir el firewall, el primer callback trae el 6, y el 4 y el 5 ya no se
  pedían nunca. Lo mismo en la primera sincronización, si el callback entregaba algo antes de la primera
  recuperación.

El Sizer acepta la suscripción con cualquier dirección, así que nada fallaba que lo delatara.

## Decisión
- **Un cursor de recuperación propio por tipo de evento,** en `inbox_recovery_cursors`. Significa «hasta aquí no hay
  huecos»: todo lo anterior ya está en el inbox o pasó antes de que STR se suscribiera.
- **Empieza antes de la primera suscripción,** en el último id del Sizer. No trae el historial. Va antes de
  suscribirse para que lo que pase entre los dos pasos lo traiga la recuperación aunque el callback no llegue. Cuesta
  una llamada más por tipo de evento, solo la primera vez, y pasa por `SizerCallGate` como las demás. Una instalación
  que ya tenía eventos empieza en el último recibido, como antes, sin llamar al Sizer.
- **Avanza con lo que trae `GetEvents`,** hasta el mayor id que devolvió el Sizer. No avanza hasta el último que dijo
  tener: si `GetEvents` no incluyera su extremo (T2), el cursor no lo saltaría. Ese evento entraría con la
  recuperación que sigue a otro evento del mismo tipo: se atrasa, pero no se pierde. La prueba del 3 de diciembre
  indica que `GetEvents` sí incluye sus extremos; pedir más allá del último id evitaría el atraso, pero no se sabe cómo
  responde el Sizer a un rango que no existe.
- **Avanza también con lo que el callback entregó seguido del cursor.** Cada tipo de evento lleva su propio contador
  consecutivo: en la prueba del 3 de diciembre, `PackComplete` fue de 1 a 677. Con el callback bien, la recuperación
  no le pide al Sizer lo que ya llegó. Ante el primer hueco se detiene y lo pide. Si los ids de algún tipo no fueran
  seguidos, solo se pediría de más.
- **Solo cuenta lo que entró al inbox después de la marca del cursor:** el mayor id del inbox al crearlo o al
  detectar un reinicio de la numeración. Lo anterior puede ser de otra numeración del Sizer, con los mismos ids, y no
  debe contar como entregado. La marca no se mueve en cada guardado: lo que el callback entrega mientras se espera
  `GetEvents` quedaría debajo de ella, y la siguiente recuperación volvería a pedirlo.
- **Lo que hay hasta el cursor se descarta por id.** Así no entra un evento anterior a la suscripción, que crearía
  packs que ya no esperan ningún bin, se incluyan o no los extremos de `GetEvents`. Tras un reinicio de la
  numeración, todo lo que llega es nuevo y el cursor sigue a la numeración nueva.
- **Un id negativo es «sin eventos».** Si el Sizer todavía no tiene eventos de un tipo y responde un id negativo, el
  cursor empieza en 0 y la recuperación no pide nada: no es un reinicio de la numeración.
- Con el callback bloqueado, los eventos entran cada `Sizer:ResubscribeMinutes` por la recuperación, y la vista
  Técnico avisa que solo llegan por ahí (ADR 0016).
- **`CallbackUrl` en localhost con el Sizer en otra máquina:** mientras no llegue nada por el callback, el Sizer sale
  en rojo en la vista Técnico, con la dirección que hay que poner, y queda un aviso en el log al arrancar. STR se
  suscribe igual. Si el Sizer también está en localhost no avisa, y un callback que ya llegó quita el rojo: un
  simulador en la misma PC puede estar configurado con su IP de red.

## Alternativas descartadas
- **Pedir desde 0 la primera vez:** traería todo el historial del Sizer, con packs viejos que se ligarían con bins
  nuevos.
- **Seguir con el último recibido y tomar el punto de partida antes de suscribirse:** resuelve la primera
  sincronización, pero no el firewall que se abre entre dos recuperaciones.
- **Pedir siempre desde el cursor, sin avanzar con lo que entregó el callback:** cada sincronización pediría los
  últimos 10 minutos de eventos aunque ya hubieran llegado. El Sizer atiende una petición a la vez y bloquea la
  pantalla del operador mientras responde.
- **Guardar el cursor en memoria:** si STR se reinicia, se pierde lo que pasó entre una corrida y otra.
- **No arrancar con la `CallbackUrl` en localhost:** STR no ve todas las rutas de la red. Un aviso basta, y la vista
  Técnico lo deja en rojo.

## Consecuencias
- Una migración nueva: la tabla `inbox_recovery_cursors`.
- Los eventos que el Sizer generó justo antes de que empezara el cursor no entran si el callback no los entregó:
  pasaron antes de la suscripción.
- El límite de la numeración reiniciada con STR caído (`docs/integraciones/sizer.md`) ahora es respecto del cursor.
- Restaurar un respaldo sigue sin ser seguro con la suscripción encendida (`docs/despliegue.md`, «Respaldos»): el
  cursor restaurado pide desde donde iba el respaldo.
