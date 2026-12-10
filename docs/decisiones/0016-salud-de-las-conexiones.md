# 0016. Salud de las conexiones, configuración visible y registro de corridas

**Estado:** aceptada (7 de diciembre de 2026).

## Contexto
En las pruebas en planta, STR se suscribió al Sizer sin errores, pero el Sizer no podía alcanzar la dirección del
callback (un firewall en la laptop). Desde el dashboard no había forma de verlo: los eventos simplemente no llegaban.
Tampoco se veía con qué dirección del Sizer corría STR, ni cuándo había estado apagado, que es cuando lo que manda el
PLC puede perderse.

## Decisión
- **`GET /api/status`** arma la salud de cada componente (STR, base de datos, Sizer, PLC y ERP) en verde, amarillo,
  rojo o gris, con un mensaje que dice qué revisar. La vista Técnico la muestra y la pestaña lleva una insignia.
- **La salud no llama al Sizer.** Sale de la base de STR (último evento de cada origen, lo que sigue sin procesarse, el
  outbox) y de lo que STR registró en `SizerConnectionStatus`: `SizerCallGate`, por donde pasa toda llamada, guarda cómo
  terminó la última; el worker de suscripción, qué respondió el Sizer a cada suscripción; y el endpoint del callback,
  cuándo llegó lo último por ahí. Así el dashboard puede refrescarla cada 15 s sin pegarle a un Sizer que atiende una
  petición a la vez.
- **Si el callback funciona se sabe por el callback, no por el inbox.** La recuperación con `GetEvents` también llena el
  inbox, así que con el callback bloqueado los eventos seguirían llegando, con la pausa de la resuscripción, y el inbox
  diría que todo está bien. La evidencia de un callback que no llega es una recuperación *tardía*, posterior a la
  primera de la corrida, que agrega eventos nuevos: con el callback bien ya habrían llegado por ahí. La primera
  recuperación trae lo que pasó con STR abajo y no culpa a la red. Si la suscripción está encendida sin
  `Sizer:CallbackUrl`, se dice cuál falta.
- **Los problemas de conexión van primero**, y los eventos abandonados solo cuentan si son del último día: hoy no se
  pueden reprocesar, y uno viejo dejaría el rojo para siempre, tapando lo demás.
- **Los errores de la base se muestran con un texto propio.** El mensaje de Npgsql puede traer el usuario de la base;
  completo va solo al log.
- **Lo que no se pudo leer no se afirma.** Con la base caída, los huecos salen como «no se pudo consultar» y no como
  «sin huecos»: con eso se decide si faltan lecturas o pesos de un periodo.
- **Del PLC solo se sabe el último evento.** Sin un latido (pregunta M10), una línea parada y un PLC sin comunicación se
  ven igual; el dashboard lo dice.
- **La configuración se ve, pero no se edita.** Sin usuarios ni roles (E3), editarla desde la web sería abrirla a quien
  llegue. Tampoco lleva secretos: de la cadena de conexión solo salen el servidor y la base, y de las URLs se quita
  cualquier usuario o contraseña.
- **Cada corrida de STR queda en `service_runs`**: una fila al arrancar, un latido cada minuto y la hora de parada.
  Entre una corrida y la siguiente queda el hueco en que STR no estuvo corriendo. Lo que mandó el PLC en ese hueco
  pudo no llegar: PENDIENTE de saber si el PLC guarda y reenvía lo que no pudo entregar (pregunta M4). La parada cuenta
  desde que STR empieza a apagarse, que es cuando deja de recibir eventos, aunque el proceso tarde más en terminar (se
  da de baja del Sizer). Si se cae sin detenerse, el hueco empieza en su último latido y se marca como aproximado.
- Los huecos se muestran en la vista Técnico (últimos 30 días) y en la trazabilidad de cada lote que estuvo en la línea
  mientras STR no corría: ahí pueden faltar lecturas, pesos o bins de salida.

## Alternativas descartadas
- **Consultar al Sizer para saber si responde.** Serían llamadas en ciclo, prohibidas (ADR 0014).
- **Guardar el estado del Sizer en la base.** Lo que importa es lo de la corrida actual, y en memoria no agrega
  escrituras por cada llamada.
- **Editar la configuración desde el dashboard**, como el sistema de otro proveedor que revisamos: no sin usuarios.

## Consecuencias
- Una migración nueva: la tabla `service_runs` y un índice del inbox por origen y hora de llegada, para que el último
  evento de cada origen no recorra todo el inbox en cada refresco.
- Los huecos empiezan a registrarse con esta versión: lo de antes no aparece.
- Con dos procesos de STR a la vez, sus corridas se enciman y no se ve hueco entre ellas.
