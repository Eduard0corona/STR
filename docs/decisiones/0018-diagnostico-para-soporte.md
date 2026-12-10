# 0018. Diagnóstico para soporte

**Estado:** aceptada (10 de diciembre de 2026).

## Contexto
En las pruebas en planta, cada falla se diagnosticaba con capturas de pantalla de la consola y del dashboard, una por
una. Faltaba un solo texto con lo que soporte necesita para entender qué pasa sin entrar al servidor.

## Decisión
- **`GET /api/diagnostics`** devuelve un texto plano con lo que muestra la vista Técnico y algo más:
  - la salud de cada componente;
  - lo que STR registró de sus llamadas al Sizer, las suscripciones y el último callback;
  - el cursor de la recuperación de cada tipo de evento, con el último recibido (ADR 0017);
  - los eventos sin procesar más recientes, con su error en una línea y cortado;
  - cuándo no estuvo corriendo STR;
  - la configuración.

  Con `?download=true` se descarga como `.txt`.
- **No llama al Sizer** y lee lo mismo que `GET /api/status` (ADR 0016), así que se puede pedir en cualquier momento.
- **Sin secretos.** La configuración sale de `StatusConfig`, que quita usuarios y contraseñas. Los errores de los
  eventos ya se ven en el dashboard.
- **Responde aunque la base no responda.** Lo que sale de la base dice «No se pudo consultar», y el resto llega igual,
  que es cuando más se necesita.
- **El botón «Copiar diagnóstico» de la vista Técnico prueba tres formas de copiar.** En planta el dashboard va por
  `http` y no por `https`, y ahí el navegador no permite `navigator.clipboard`. Así que primero intenta esa, luego el
  método anterior (`execCommand`) y, si tampoco funciona, muestra el texto para copiarlo a mano. El enlace de descarga
  funciona siempre.
- La guía de fallas por síntoma está en `docs/operacion.md`, y empieza por copiar el diagnóstico.

## Alternativas descartadas
- **Armar el texto en el navegador con `/api/status`:** faltarían los cursores de la recuperación y los eventos sin
  procesar, y habría dos lugares que mantener.
- **Un JSON en vez de texto:** se pega en un correo o un chat y lo lee una persona.

## Consecuencias
- El texto crece con los eventos sin procesar, con tope de 10 y errores de 300 caracteres.
- El endpoint no tiene autenticación, como el resto del dashboard (E3).
