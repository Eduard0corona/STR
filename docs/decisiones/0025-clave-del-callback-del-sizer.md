# 0025. Clave del callback del Sizer y tope a lo que entra por las integraciones

**Estado:** aceptada y construida el 23 de diciembre de 2026 (fase 4 del diseño de seguridad, primera parte). Falta
probarla con el simulador del Sizer y con el Sizer real.

## Contexto
Las integraciones (`/integrations/*`) no piden sesión: el PLC y el Sizer no inician sesión como una persona. Hasta
ahora cualquiera en la red de la planta podía mandar un `PackComplete` falso a `/integrations/sizer/events`, que entra
al inbox y se liga con un bin de salida. La API del Sizer no autentica ni manda headers propios en el callback: lo único
que STR controla es la URL que le da al suscribirse.

La fase 4 del diseño de seguridad tiene cuatro partes: la clave del PLC, la del Sizer, el puerto 5080 solo para
integraciones y el Simulador por HTTPS. La del PLC depende de si el Allen-Bradley puede mandar un header propio (M15).
El usuario decidió empezar por lo que no depende de la planta (23 de diciembre de 2026).

## Decisión
- **La clave del Sizer va como último tramo de `Sizer:CallbackUrl`**:
  `http://IP-DE-STR:5080/integrations/sizer/events/<clave>`. STR la manda al Sizer al suscribirse, así que vive en un
  solo lugar, la configuración de STR, y no hay que capturarla en la PC del Sizer.
- **Con clave configurada**, el callback solo entra por `/integrations/sizer/events/<clave>`; una clave equivocada
  contesta `401` y queda en el log sin la clave; la ruta sin clave contesta `404`. **Sin clave**, la ruta sin clave
  sigue como antes, para desarrollo y para una planta que todavía no la configura, y la vista Técnico lo dice en
  «Configuración» («sin clave: cualquiera en la red puede mandar eventos del Sizer»). Una de menos de 24 caracteres
  se rechaza (`401`) y sale como «corta»: así tampoco pasa el marcador `CLAVE` de `deploy/str.env.example` si nadie lo
  cambió, que está en el repositorio. La clave puede traer «/» (una de base64). **Si la URL no se puede leer** (otra ruta, un prefijo
  antes de `/integrations`, algo que no es una URL), STR no la toma por «sin clave»: rechaza el callback en las dos
  rutas y la vista Técnico lo dice, porque quien la escribió cree tener una clave.
- **La clave no sale de STR**: la vista Técnico, el diagnóstico, la tarjeta del Sizer y el log muestran
  `…/integrations/sizer/events/****`. El log de cada request de ASP.NET Core
  (`Microsoft.AspNetCore.Hosting.Diagnostics`) queda solo con advertencias, fijado en código para que la configuración
  no lo vuelva a encender: llevaba la ruta, y con ella la clave. En su lugar, cada callback deja
  «Callback del Sizer recibido desde <IP>».
- **Todo lo que entra por `/integrations` tiene un tope de 64 KB** (`413` si lo pasa, también un cuerpo por partes). Lo
  que manda el PLC y un evento del Sizer pesan unos cuantos KB. En el contrato v1 del PLC también es `413`, no el `503`
  de «reenvíalo»: reenviarlo de su CSV no lo arregla y detendría lo que viene detrás.

## Consecuencias
- Quien tenga acceso a la configuración de STR, o vea la red sin cifrar entre el Sizer y STR, puede ver la clave: el
  callback va por HTTP. Protege contra un equipo cualquiera de la red, no contra quien escucha el tráfico.
- Cambiar la clave: se cambia `Sizer__CallbackUrl` y se reinicia STR. Al apagarse, STR da de baja la URL vieja
  (`UnSubscribe`), y al arrancar se suscribe con la nueva. **Sin verificar:** si ese `UnSubscribe` no se completa (un
  corte, el Sizer ocupado), no sabemos si el Sizer reemplaza la URL de cada evento o guarda las dos; T3 solo probó
  volver a suscribirse con la misma URL. Si guarda las dos, seguiría mandando cada evento también a la vieja, con un
  `401` cada vez, y STR no puede quitarla solo (la resuscripción usa siempre la nueva).
- Pendiente de la fase 4: la clave del PLC (M15), y que el puerto HTTPS deje de atender `/integrations`. Hoy no se
  puede cerrar: el Simulador del dashboard manda sus pasos a `/integrations` por HTTPS. Se cierra al quitar el
  Simulador antes de producción o al pasarlo a sus propios endpoints con sesión.
