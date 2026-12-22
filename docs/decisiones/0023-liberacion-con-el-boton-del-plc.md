# 0023. La liberación de un bin en revisión se hace con el botón del PLC

**Estado:** aceptada (19 de diciembre de 2026) y construida el 21 de diciembre. Falta acordar con el mecatrónico el
formato del request de la decisión (M14).

## Contexto
Cuando STR no puede validar el lote de un bin de recepción (lote no registrado, lote cerrado, código ilegible), el
contrato v1 responde `review` y el PLC deja el bin detenido. Hasta ahora el operador decidía en la vista Operación de
STR (Liberar o Rechazar) y el PLC consultaba el estado de la lectura hasta ver la decisión
([plc-contrato-v1.md](../integraciones/plc-contrato-v1.md), sección 2). La pantalla de liberación era la pregunta E2.

En la junta del 19 de diciembre el mecatrónico explicó que el panel de Rochin ya tiene un botón de continuar conectado
al PLC: en una emergencia con STR caído, el operador valida el bin a mano y lo suelta con ese botón; si no lo presiona,
el bin se rechaza. Solo los bins aceptados quedan en el CSV del PLC ([preguntas-abiertas.md](../preguntas-abiertas.md),
19 de diciembre).

Había tres formas de resolver un bin en revisión con STR funcionando: decidir en STR y que el PLC consulte, decidir con
el botón del PLC y avisarle a STR, o permitir las dos.

## Decisión
- **Un bin en revisión se libera o se rechaza siempre con el botón del PLC**, con STR funcionando o caído. Es un solo
  lugar para decidir, el que la línea ya usa en la emergencia, y el PLC no tiene que consultar a STR cada pocos
  segundos.
- **El PLC le manda a STR la decisión** en un request propio, con el id de la lectura, y STR la registra: el bin pasa a
  liberado o rechazado, como hoy con los botones de la vista Operación. El request entra por el inbox con su clave
  única, como cualquier otro del PLC, así que un reenvío desde el CSV no duplica nada.
- **Un bin liberado que no tiene lote registrado se saca de la línea a mano** (decisión del usuario, 22 de diciembre de
  2026). Vale para un lote no registrado y para un bin sin código («No read»): STR no crea el lote ni lo liga a otro, y
  registra el bin como rechazado, con el motivo. Un lote cerrado sí está registrado: liberarlo lo reabre, como hoy (E15).
- **Lo que llega del CSV se registra como lo manda el PLC** (decisión del usuario, 22 de diciembre). Con STR caído, el
  operador valida a mano y deja pasar el bin, y su fruta se empaca. Cuando el PLC reenvía esa lectura (`resent`), el bin
  queda liberado con el lote de su código, aunque STR no lo tuviera registrado (lo crea) o ya hubiera cerrado (no lo
  reabre), y sin lote si fue «No read». STR no activa el lote, tampoco uno registrado que esperaba su primer bin. La
  regla anterior, rechazar y sacar a mano, vale solo con STR
  funcionando, cuando el bin todavía está detenido. Esos bins llevan un estado propio, «Liberado a mano (CSV)», y la
  vista Técnico y el diagnóstico los cuentan, para ver si pasa seguido o muy de vez en cuando. Vale también cuando STR
  sí había guardado la lectura pero el PLC no recibió la respuesta: un bin en revisión, o rechazado por una liberación
  del panel sin lote registrado, queda liberado a mano cuando su lectura vuelve del CSV.
- **Un rechazo del panel sobre un bin que STR había validado se registra** (decisión del usuario, 22 de diciembre): pasa
  cuando la respuesta de STR a la lectura se pierde y el operador no presiona continuar. El bin queda rechazado y sin
  lote. Una liberación sobre un bin validado no cambia nada. **Pendiente, sin decidir:** si ese bin era el primero de
  un lote que esperaba, STR ya activó el lote al validarlo, y el rechazo no lo desactiva; con
  `Traceability:ActivateBatchesInSizer` encendida, el Sizer también cambió de lote. Hay que decidir si el lote queda
  activo o se revierte antes de encender la bandera (se cruza con E15 y E16).
- **La vista Operación sigue mostrando los bins en revisión**, para que se vean, pero sin los botones Liberar y
  Rechazar.
- La consulta del estado de una lectura (`GET /reception/reads/{station}/{requestId}`) se queda solo para el caso en
  que STR contestó `202` y todavía no decide.

## Consecuencias
- E2 queda respondida: la pantalla de liberación es el panel de Rochin.
- Los endpoints `/api/inbound-bins/{id}/release` y `/reject` ya no los usa el dashboard. Se quitan después de fusionar
  los usuarios (PR #33), que los toca.
- Quién liberó un bin deja de ser un usuario de STR. Si el request trae quién lo decidió (`operator`), se guarda en el
  bin; si no, queda como «panel del PLC».
- Un bin sin código de lote («No read») que el operador libera con el botón queda rechazado en STR, como uno de un lote
  no registrado: se saca de la línea a mano. Eso responde la pregunta E18.
- Falta acordar el formato del request (M14). Lo que se reenvía desde el CSV se distingue por `"resent": true`; falta
  confirmar que el reenvío la trae siempre (M13).
