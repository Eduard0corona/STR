# Preguntas abiertas y respuestas de la planta

Las respuestas se copian textuales, con fecha y quién respondió. No resolver por cuenta propia lo que sigue abierto.

## Abiertas

### Para el mecatrónico (PLC Rochin)

Respondió el 11 de diciembre de 2026 (abajo, en «Respondidas»). M2, M7 y M8 quedaron cerradas; lo que sigue es lo que
faltó en las demás.

| # | Pregunta | Por qué importa |
|---|---|---|
| M1 | ¿Qué marca y modelo es el PLC? El protocolo ya está: API REST, y Modbus TCP como segunda opción. | Define el adaptador si se usa Modbus. |
| M3 | El id único de cada request: ¿es un consecutivo o un identificador como un GUID? ¿Es único por estación o en todo el PLC? ¿Se reinicia, por ejemplo al reiniciar el PLC? | La clave del inbox es `station:eventId`: si el id se reinicia, un evento nuevo se tomaría por repetido y se perdería. |
| M4 | Lo que guarda en el CSV cuando STR no responde: ¿el PLC lo reenvía solo cuando STR vuelve, o alguien tiene que importar el archivo? ¿Con el mismo id único y en el mismo orden? | Si lo reenvía con el mismo id, el inbox descarta lo repetido. Si hay que importarlo, STR necesita una forma de cargarlo. |
| M5 | El PLC detiene el bin y espera 5 s. ¿Qué espera en la respuesta: válido, inválido, en revisión? ¿Qué hace con el bin si STR no responde a tiempo? Con un bin en revisión, ¿cómo se entera de que el operador lo liberó o lo rechazó: vuelve a consultar a STR, cada cuánto? ¿El peso llega siempre después de la validación? | Hoy STR solo confirma que recibió el evento: la validación tiene que ir en la respuesta. Y el defecto conocido del peso depende del orden lectura, validación y peso. |
| M6 | En la salida el PLC solo manda el código del bin. ¿Dice también la estación o el lector donde se leyó? Si cada bin filler tiene su lector, STR puede saber la salida por configuración. | Sin la salida, STR no sabe con qué pack ligar el bin: hoy lo liga con el pack más antiguo sin bin de esa salida. **La más importante.** |
| M9 | Para probar: una PC con dos conexiones de red, una a la red de trazabilidad y otra a la del PLC. ¿Es para las pruebas o también para el servidor de STR en planta? ¿Qué es «Route 200»? ¿Nos pueden dar el mapa de registros o un PLC de pruebas? | Para probar contra el PLC real y saber cómo va conectado el servidor. |
| M10 | El latido por API REST: ¿cada cuánto y qué datos trae? | Para distinguir una línea parada de un PLC sin comunicación (ADR 0016). |
| M11 | En una emergencia la línea podría seguir sin STR: ¿quién lo decide y cómo se entera STR de cuándo entró y salió de ese modo? | Para que el periodo sin trazabilidad quede registrado. Se complementa con E12. |
| M12 | ¿Los estados de la recepción de [integraciones/plc-estados.md](integraciones/plc-estados.md) corresponden a lo que hace la línea? ¿Qué evento manda el PLC en cada cambio y quién lo inicia? | Define qué manda el PLC cuando falla una lectura o un pesaje y si el peso puede traer el identificador de su lectura. |

### Para el encargado

| # | Pregunta | Por qué importa |
|---|---|---|
| E1 | ¿El lote se valida contra el lote asignado al Sizer o contra el ERP? ¿Quién lo decide y para cuándo? | Hoy se valida contra lotes registrados en STR. |
| E2 | ¿La pantalla con el botón de liberación es parte de STR o del panel de Rochin? | Define alcance del frontend. |
| E4 | ¿Los bins de entrada traen código único por bin, o solo el código de lote? | Hoy una lectura equivale a un bin. Con código por bin, el peso se podría ligar a su propia lectura. |
| E5 | ¿Se permite repesar un bin? ¿El segundo peso reemplaza al primero? | Distinguir repesaje de duplicado. |
| E6 | ¿Los bins se reutilizan con el mismo código? | Si sí, el código solo no puede ser único. |
| E7 | ¿Se permite dejar pasar un bin y capturar su peso después? | Respuesta 8 lo deja "por valorar". |
| E8 | ¿Quién crea los lotes en el Sizer: el operador o STR? | Define si STR usa `AddBatch`/`ChangeBatch`, y qué hacer con un evento cuando el Sizer no responde (pendiente de diseño, README «Pendientes»). |
| E9 | ¿En qué campo del lote del Sizer va el código del ERP? | Hoy va en `Name`. |
| E10 | ¿El ERP de destino es SAP, Oracle o ambos? ¿Cómo recibe los datos y qué campos pide? | Define los adaptadores de ERP. |
| E11 | ¿SAP acepta una clave de idempotencia? | Evitar duplicados en el destino. |
| E12 | ¿Qué hace la línea si STR está caído? ¿Hace falta un servidor de respaldo? | Disponibilidad. También define qué hacer con un evento que no se pudo procesar y si la API debe arrancar cuando la base no responde. |
| E13 | ¿Cuáles salidas del Sizer llenan bins y cuáles no entran en la etapa 1? | Hoy es configuración (`BinOutletIds`). |
| E14 | ¿El 15 de marzo es solo la etapa 1? ¿La etapa 2 tiene fecha? | Alcance. |
| E15 | Un bin de un lote que ya se cerró: ¿se rechaza y se pasa a mano, o se reabre el lote? | Hoy, liberarlo reabre el lote, y con `ActivateBatchesInSizer` encendida lo activa en el Sizer y desplaza al lote que corre (README «Pendientes»). Propuesta: no reabrir en silencio, sino rechazarlo o pedir una confirmación explícita. |
| E16 | Cuando llega el primer bin de otro lote, ¿el operador confirma el cambio antes de que STR cambie de lote? ¿En qué pantalla? | Evita cambiar de lote por una lectura equivocada. Se cruza con E2, E8 y el cambio 8 de [integraciones/plc-estados.md](integraciones/plc-estados.md). |
| E17 | ¿El ERP puede dar los lotes del día con productor, huerta, variedad y cuántos bins se esperan? | STR mostraría el avance de cada lote y avisaría cuando uno recibe más bins de los esperados, que suele ser un lote equivocado. También reemplazaría el registro manual de lotes, que hoy solo está en el simulador (E1). |

### Para el cliente

| # | Pregunta |
|---|---|
| C1 | Campos exactos del código que se lee en recepción (lote, día y qué más). |

### Para TOMRA o por verificar con el simulador

| # | Pregunta |
|---|---|
| T2 | Si `from` y `to` de `GetEvents` son inclusivos. La prueba del 3 de diciembre indica que sí, pero por inferencia: falta una llamada directa. |

T1, T3 y T4 se respondieron con el simulador (abajo, «3 de diciembre de 2026»).

## Respondidas

### 17 de diciembre de 2026 — Equipo de desarrollo (diseño de seguridad)

**E3. ¿Los operadores inician sesión con usuario propio?**
Sí. Cada persona tiene su usuario en STR (no hay dominio de Windows). Los roles: operadores, supervisores, calidad,
dueños, soporte y administradores. Los operadores no tienen gafete, así que en la estación de línea se identifican
con un PIN; eso llega en la fase de la estación. Diseño en `superpowers/specs/2026-12-17-seguridad-design.md`;
decisión en [ADR 0022](decisiones/0022-usuarios-y-roles.md).

### 23 de noviembre de 2026 — Encargado

**¿Qué es CPC en "comunicación a través de CPC"?**
Fue un error de dedo; en realidad era PLC Rochin.

**¿Qué es el "pack printing AP"?**
Es una aplicación que se va a utilizar en la segunda etapa del proyecto. Sirve para la impresión de las etiquetas para las cajas.

**4. El código que se lee en recepción, ¿identifica el lote, el bin o ambos? ¿Quién lo genera?**
> Lote, dia, etc, esa informacion se la voy a solicitar al cliente, para confirmar que informacion vas extrar. PEro principalmente el lote, porque con esa informacion validas que esta entrando el lote correcto.

**5. ¿Contra qué debe validar STR el lote? ¿Qué pasa si no es válido?**
> Puede haber dos manera A) Se descarga los lotes a correr al Sizer y se valida con el lote asignado al Sizer , B) lo valida con el lote definido en ERP. Si no es valido, existen dos posibilidades : a) se Rechaza (re reazali un proceso de sacar el bin de manera manual, b)Fue un falta positivo y de con una validacion visual y con un boton en un panatlla de deja pasar el bin

**6. ¿Los bins de salida ya traen código desde vacíos? ¿Cómo se sabe qué salida del Sizer llenó cada bin?**
> Si , ya lo traen , todos los bins traes su codigo unico. La AP Sizer, te va indicar que esta asignado a cada salida.

**7. ¿El peso es bruto o neto? ¿De dónde sale la tara?**
> El peso en neto , la parte de Automatizacion se encarga de tarar el sistema mecanico/electronico, y te va entregar un el peso ya neto.

**8. Si falla una lectura de código o un pesaje, ¿se detiene la línea o se captura manualmente?**
> tenemos opciones para que no pare el proceso. A)Ya sea dar revesar a los transportadores y recalibrar el tren de pesado. B) dejar pasar el bin y cargarle el peso de manera manual , con una bascula enpiso, etc , tenemos que valorarlo

### 24 y 25 de noviembre de 2026 — Equipo de desarrollo

- La licencia de API del Sizer, para uso y para pruebas, ya se tiene.
- El Sizer es versión 14. El simulador ya corre y estará en la misma red que STR.
- El Sizer de la planta aún no está instalado ni configurado; eso es hasta el final. Primero se simula el flujo.
- STR es backend con integraciones, dashboard de monitoreo y consultas de trazabilidad.
  .NET con PostgreSQL sobre Linux en planta. Una planta, varias configuraciones. Entrega el 15 de marzo.
- El frontend es React con SignalR.

### 3 de diciembre de 2026 — Prueba con el simulador del Sizer

Resumen propio de lo que se vio; detalle y payloads en
[pruebas/2026-12-03-simulador-sizer](pruebas/2026-12-03-simulador-sizer/README.md).

- **T1.** Cada evento llega como `{Id, EventName, EventTime, EventArgs}`, con `EventArgs` como mapa de textos. A veces
  vienen varios eventos en un solo POST. El parser de STR los reconoció todos: ninguna fila `unparsed`.
- **T3.** Volver a suscribirse con el mismo `callbackUri` no duplicó las entregas. Solo se vio con `PackComplete`.
- **T4.** `ChangeBatch` con solo `Name` y `AvoidLayoutChange = true` fue aceptado y respondió el id del lote nuevo.
  El `BatchChange` siguiente trajo ese mismo id.

### 11 de diciembre de 2026 — Mecatrónico

Junta del 11 de diciembre. Preguntas M1 a M11; M12 (los estados de la recepción) quedó sin responder.

**M1. ¿Qué marca y modelo de PLC es, y con qué protocolo hablará con STR: OPC UA, Modbus TCP, MQTT u otro?**
> API REST y como segunda opcion Modbus TCP.

**M2. ¿El PLC manda los eventos por su cuenta, o STR tiene que consultarlo?**
> PLC va consultar STR tiene que tener API para que PLC le mande los request.

**M3. ¿Puede mandar un número consecutivo en cada evento?**
> Id único en cada request

**M4. Si STR no responde, ¿el PLC guarda los eventos y los reenvía, o se pierden?**
> Si, en un archivo CSV

**M5. ¿El PLC detiene el bin hasta que STR valida el lote? Si es así, ¿en cuánto tiempo tiene que responder STR?**
> Si, 5 segundos.

**M6. En la salida, ¿el PLC manda la salida del Sizer junto con el código del bin?**
> Solo te mandaría el código del bin (PLC) y Toca a STR cachar Pack complete.

**M7. El aviso de pack completo, ¿lo recibe el PLC, STR o ambos? ¿El Sizer se lo puede mandar al PLC por Modbus?**
> Lo recibe STR.

**M8. ¿Qué señales se intercambian el Sizer y el PLC en los bin fillers, como «bin listo» o «bin lleno»?**
> no le compete a STR

**M9. ¿Nos puede dar un PLC de pruebas o el mapa de registros?**
> PC que tenga dos conexiones de red independientes. conexión trazabilidad y otra para PLC
> Route 200

**M10. ¿El PLC puede mandar un latido cada cierto tiempo, aunque no pasen bins?**
> Si , por api rest

**M11. Si STR cae, ¿el PLC puede seguir trabajando sin STR y avisar cuándo entra y sale de ese modo?**
> En un caso de emergencia, se podría.

## Lo que la API del Sizer sí respondió

Ver [integraciones/sizer.md](integraciones/sizer.md). En resumen: campos del `PackComplete`, forma de los eventos,
cómo se activan los lotes y que ningún endpoint relaciona un bin físico con un pack.
