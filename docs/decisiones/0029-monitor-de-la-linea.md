# 0029. El monitor de la línea se lee de lejos

Fecha: 31 de diciembre de 2026. Estado: aceptada y construida. Probada en el navegador, no en un monitor de la planta.

## Contexto

Una pantalla registrada (ADR 0024) mostraba la vista Operación tal cual: la página de una computadora en un monitor
colgado. En 1920 × 1080 ocupaba 1248 px de ancho, el motivo por el que un bin está detenido medía 14 px, y la página era
más alta que la pantalla, sin nadie que la bajara. Decía por qué se detuvo un bin, pero no qué hacer: eso solo estaba en
`docs/operacion.md`.

## Decisión

- **Una pantalla registrada muestra el monitor de la línea** (`LineMonitor`) en lugar de Operación. Las personas siguen
  viendo Operación con sus tablas.
- **Lo detenido ocupa casi todo:** cuántos bins son y los 6 que llevan más tiempo, con estación, hora, código, motivo y
  qué hacer. Si hay más, dice cuántos. Abajo, los lotes activos, el último bin validado y los packs que esperan bin.
- **Cabe completo** en 1920 × 1080, 1366 × 768 y 1024 × 768. En un teléfono sí se desplaza.
- **Qué hacer sale de `docs/operacion.md`, según cómo está el lote ahora.** El motivo se guarda al leer el bin; si un
  supervisor registra el lote después, el bin ya se puede liberar y decir «sácalo» sería un error. Por eso
  `GET /api/overview` manda el estado actual del lote (`lotStatus`) de cada bin en revisión. Con un motivo desconocido no
  se da ninguna instrucción.
- **Sin conexión lo dice en grande** y no afirma «Nada detenido»: una pantalla congelada parecería una línea sana.
- **Cada aviso lleva su hora.** En un monitor nadie lo cierra, y uno de ayer parecería de ahora.
- **Cada estado lleva un símbolo** (✓, !, ✕) además del color, también en Salud: el verde y el rojo se confunden con
  daltonismo.

## Consecuencias

- La actividad reciente ya no se ve en el monitor; está en el dashboard de cada persona.
- «Packs esperando bin» cuenta los 30 packs más recientes, los que trae el resumen, y así lo dice.
- **Pendiente (E15):** qué hacer con un bin de un lote cerrado. El monitor repite lo que dice hoy la guía: continuar solo
  si ese lote de verdad sigue. Si la respuesta cambia, cambian `whatToDo` y la guía.
