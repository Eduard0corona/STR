# Estados de la recepción: propuesta para el mecatrónico

**Estado: propuesta para revisar con el mecatrónico (pregunta M12).** No es lo que hace STR hoy («Lo que hace STR
hoy», abajo). Sale de las respuestas 5 y 8 del encargado ([preguntas-abiertas.md](../preguntas-abiertas.md)) y del
modelo de estados de un sistema de otro proveedor que revisamos, adaptado a STR.

La idea es recorrer el diagrama con el mecatrónico y confirmar, en cada cambio, si existe en la línea, quién lo
inicia, qué evento manda el PLC y si el bin espera detenido. Lo que conteste se copia textual en
[preguntas-abiertas.md](../preguntas-abiertas.md), y el contrato de [plc.md](plc.md) se ajusta en el mismo cambio.

## Lo que ya respondió el mecatrónico (11 de diciembre)

- **Cambio 1:** el PLC detiene el bin hasta que STR valida.
- **Cambio 2:** el PLC manda el código leído en un request a una API REST de STR, con un id único.
- **Cambio 6:** STR tiene 5 s para responder.
- **Sin respuesta todavía:** los demás cambios. Sobre todo, qué espera el PLC en la respuesta (válido, inválido, en
  revisión), qué hace si STR no responde a tiempo, cómo suelta un bin en revisión y si el peso trae el identificador
  de su lectura (M5, M12).

## Lo que respondió el 19 de diciembre

- **Cambio 3:** si no pudo leer, el PLC manda `"No read"` en el campo del código.
- **Cambio 4:** no hay reversa ni relectura. El cambio 5 se vuelve el 3: sin lectura, el bin queda en revisión.
- **Cambio 6:** el PLC espera `valid` para soltar el bin. Si STR no responde en 5 s, el bin se detiene y el operador
  valida a mano si es el lote correcto.
- **Cambios 11 y 12:** el operador decide con el botón de continuar del panel de Rochin, conectado al PLC; si no lo
  presiona, el bin se rechaza. Se decidió que así sea siempre, con STR funcionando o caído, y que el PLC le mande la
  decisión a STR ([ADR 0023](../decisiones/0023-liberacion-con-el-boton-del-plc.md)).
- **Cambio 13:** el peso no trae hoy el id de su lectura, pero se puede agregar. Si el peso llega siempre después de
  la validación depende de la posición de la cámara.
- **Cambios 14 y 15:** el PLC siempre pesa; si no pudo, manda un número aleatorio (nunca ha pasado). No hay repesaje
  ni peso a mano. Falta pedirle que mande el peso vacío o una marca de error (M17).
- **Sin respuesta:** el cambio de lote (8 a 10) y lo que espera el PLC cuando el lote no es válido (cambio 7).

## Diagrama

Cada cambio lleva un número para ubicarlo en la tabla.

```mermaid
stateDiagram-v2
  state "Esperando lectura" as Lectura
  state "Lectura fallida" as Fallida
  state "Validando" as Validando
  state "En revisión" as Revision
  state "Primer bin del lote siguiente" as Siguiente
  state "Válido, esperando peso" as Valido
  state "Pesaje fallido" as PesajeFallido
  state "Pesado" as Pesado
  state "Rechazado, fuera de la línea" as Rechazado

  [*] --> Lectura: 1. Llega un bin al lector
  Lectura --> Validando: 2. El PLC manda el código leído
  Lectura --> Fallida: 3. El PLC avisa que no pudo leer
  Fallida --> Lectura: 4. Reversa y relectura
  Fallida --> Revision: 5. Sin lectura tras reintentar
  Validando --> Valido: 6. STR responde válido
  Validando --> Revision: 7. STR responde inválido
  Validando --> Siguiente: 8. Válido, pero de otro lote
  Siguiente --> Valido: 9. El operador confirma el cambio de lote
  Siguiente --> Revision: 10. El operador no confirma
  Revision --> Valido: 11. El operador libera
  Revision --> Rechazado: 12. El operador rechaza
  Valido --> Pesado: 13. El PLC manda el peso neto
  Valido --> PesajeFallido: 14. El PLC avisa que no pudo pesar
  PesajeFallido --> Pesado: 15. Repesaje o peso manual
  Pesado --> [*]: 16. Sale al volcador
  Rechazado --> [*]
```

## Cada cambio

| # | Cambio | Lo inicia | Lo que hace STR hoy | Qué preguntar |
|---|---|---|---|---|
| 1 | Llega un bin al lector | Línea | Nada: STR no sabe que llegó. | ¿El PLC detiene el bin en el lector? (M5) |
| 2 | El PLC manda el código leído | PLC | `LotCodeRead`. | ¿Qué trae el evento: código, consecutivo (M3), estación, hora? ¿Por qué protocolo (M1)? |
| 3 | El PLC avisa que no pudo leer | PLC | No existe. Un código vacío deja el bin en revisión. | ¿El PLC sabe que la lectura falló? ¿Manda un evento o no manda nada? |
| 4 | Reversa y relectura | PLC | No existe. | ¿La hace el PLC solo o alguien la ordena? ¿Cuántas veces lo intenta? (respuesta 8, opción A) |
| 5 | Sin lectura tras reintentar | PLC | No existe. | ¿Qué pasa con el bin: espera al operador, sale de la línea o pasa sin código? |
| 6 | STR responde válido | STR | Valida contra los lotes registrados en STR. Al PLC solo le confirma que recibió el evento, no el resultado. | Si el PLC espera la validación (M5): ¿cómo recibe la respuesta y en cuánto tiempo? ¿Qué hace si STR no responde? (M4, M11) |
| 7 | STR responde inválido | STR | Deja el bin en revisión: código vacío, lote no registrado o lote ya cerrado. | ¿El PLC detiene el bin mientras el operador decide? |
| 8 | Válido, pero de otro lote | STR | No existe. Lo valida y, si el lote no había empezado, lo activa sin preguntar; con `Traceability:ActivateBatchesInSizer` encendida, también en el Sizer. | Propuesta: el operador confirma el cambio de lote. ¿El PLC puede detener el bin hasta esa confirmación? Depende también de E2 y E8, del encargado. |
| 9 | El operador confirma el cambio de lote | Operador | No existe. | ¿Desde qué pantalla, la de STR o el panel de Rochin (E2)? ¿El PLC necesita una señal para soltar el bin? |
| 10 | El operador no confirma | Operador | No existe. | ¿El bin queda en revisión, como en el cambio 7? |
| 11 | El operador libera | Operador | Botón de continuar del panel de Rochin; el PLC le manda la decisión a STR (ADR 0023). | Respondido el 19 de diciembre: el botón está conectado al PLC. Falta el formato de la decisión (M14). |
| 12 | El operador rechaza | Operador | Si no presiona continuar, el PLC rechaza el bin y le manda la decisión a STR (ADR 0023). | El bin se saca a mano. Falta confirmar que el PLC manda también el rechazo (M14). |
| 13 | El PLC manda el peso neto | PLC | `InboundBinWeighed`. El peso va a la lectura validada o liberada más antigua sin peso de la estación (defecto conocido). | ¿El evento de peso puede traer el código o el consecutivo de su lectura? Así el peso queda en su propio bin, espere o no el PLC la validación. |
| 14 | El PLC avisa que no pudo pesar | PLC | No existe. | ¿El PLC detecta que el pesaje falló y lo avisa? |
| 15 | Repesaje o peso manual | PLC u operador | No existe. | Reversa y recalibración, o báscula de piso (respuesta 8). ¿Quién captura el peso manual y dónde? Si se permite, lo decide el encargado (E5, E7). |
| 16 | Sale al volcador | Línea | Nada. | — |

## Lo que hace STR hoy

- Una lectura queda en uno de cuatro estados: validada, en revisión, liberada o rechazada (`InboundBinStatus`).
- No existen la lectura fallida, el pesaje fallido ni el primer bin del lote siguiente.
- STR no le devuelve al PLC el resultado de la validación: la respuesta HTTP solo dice si guardó el evento y si era
  repetido ([plc.md](plc.md)).
- El peso no se liga a su propia lectura. Depende de M5, o del cambio 13 si el evento de peso puede traer el
  identificador de su lectura.

## Lo que no cubre

- La salida: cómo se liga cada bin con su pack (M6 a M8).
- El latido del PLC (M10) y la operación de la línea sin STR (M11), que no son estados de un bin.
