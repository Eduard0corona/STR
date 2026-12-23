# 0026. El Simulador de la línea por HTTPS, con sesión y con interruptor

Fecha: 23 de diciembre de 2026. Estado: aceptada. Fase 4 del diseño de seguridad, tarea 20 (opción B).

## Contexto

El panel «Simulador de la línea» mandaba sus pasos desde el navegador a `/integrations/plc/v1/…`, las mismas rutas del
PLC, que no piden sesión. Eso tenía tres problemas:

- El dashboard dependía de `/integrations`, así que no se podían cerrar esas rutas en el puerto HTTPS.
- Lo que mandaba no quedaba a nombre de nadie.
- En planta, el panel seguía ahí aunque no debía usarse en cuanto pasara fruta (despliegue.md, «Pendiente»).

## Decisión

- El Simulador va por `/api/sim/plc/v1/…` (lectura, estado de la lectura, peso, decisión y bin de salida), con la
  sesión y la política `Simulator` (Soporte o Admin). Por dentro llama a `PlcReception`, como el PLC: entra al inbox con
  la clave `v1:estación:requestId`.
- El paso 0, registrar el lote esperado, va por `/api/sim/lots`: el mismo registro y la misma entrada de bitácora
  (`lot-registered`) que «Registrar lote» de Operación, pero con la política del Simulador. `/api/lots` sigue pidiendo
  Supervisor.
- La estación la pone el servidor: `simulador` para la recepción y `simulador-salida` para el bin de salida. El
  Simulador no puede hacerse pasar por una estación real.
- Cada paso queda en la bitácora (`simulator-step`): quién, la estación con el `requestId`, el paso y el código HTTP.
- `Simulator:Enabled`, apagado por omisión. Apagado, todo `/api/sim` contesta `404`, también a un administrador, y el
  dashboard no muestra la vista. En desarrollo lo enciende `launchSettings.json`.
- Encendido, la salud agrega «Simulador» en rojo, en Técnico y en las pantallas de salud: no puede quedarse encendido
  en planta sin que se vea.
- `/api/sim` tiene el mismo tope de 64 KB que `/integrations`.

## Consecuencias

- El dashboard ya no llama a `/integrations`. Cerrar esas rutas en el puerto HTTPS (tarea 19) depende ahora solo de por
  dónde mande el PLC: el mecatrónico dijo que usará HTTPS, y falta saber si por el 443 o por otro puerto.
- Quitar el panel antes de producción deja de ser urgente: basta con no encender el interruptor. El código sigue ahí;
  quitarlo del todo es una decisión aparte.
- Lo que manda el Simulador sigue ligándose con los datos reales, y sus rechazos (`400`, `409`) quedan entre los del
  PLC con la estación `simulador`.
