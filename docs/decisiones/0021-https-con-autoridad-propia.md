# 0021. HTTPS con una autoridad certificadora propia de la planta

**Estado:** aceptada (17 de diciembre de 2026).

## Contexto
STR iba por HTTP en el puerto 5080: dashboard, API, SignalR y las integraciones. En una red de planta que no es de
confianza, cualquiera en la red puede leer lo que pasa y, cuando haya usuarios, sus contraseñas. El diseño de
seguridad (`docs/superpowers/specs/2026-12-17-seguridad-design.md`) pide HTTPS para las personas antes de los
usuarios: la cookie de sesión será `Secure` y sin HTTPS nadie podría iniciar sesión. La planta no tiene dominio ni
internet garantizado, y el PLC y el Sizer no se sabe si hablan HTTPS.

## Decisión
- **Una autoridad certificadora propia de la planta**, creada en el servidor con `deploy/certificados.sh autoridad`
  (RSA 4096, 10 años). Su `ca.crt` se instala una vez en cada dispositivo que abre el dashboard. Su llave se saca del
  servidor a un medio externo después de emitir el certificado.
- **El certificado del servidor** lo emite `deploy/certificados.sh servidor <ip> [nombre]`: RSA 2048, 2 años, con la
  IP (y el nombre) en el SAN. Queda en `/etc/str/tls`, `root:str` 640. La vista Técnico agrega «Certificado»: amarillo
  30 días antes de vencer, rojo vencido o ilegible.
- **Dos endpoints de Kestrel** en `str.env`: HTTPS en el 443 para las personas y HTTP en el 5080 para el PLC y el Sizer.
  En esta fase el 5080 sigue sirviendo todo, como antes; la fase de claves de equipos lo deja solo para
  `/integrations/*`. El servicio corre como `str` con la única capacidad `CAP_NET_BIND_SERVICE`, para el 443.
- **Encabezados de seguridad** en todas las respuestas (`X-Frame-Options`, `Content-Security-Policy` solo del mismo
  origen, `X-Content-Type-Options`, `Referrer-Policy`) y HSTS solo por HTTPS.
- Una instalación existente que actualiza sin agregar las líneas de Kestrel sigue por HTTP, con «Certificado» en gris.
  Si las agrega y el certificado falta, STR no arranca y el journal dice qué archivo falta: mejor no arrancar que
  arrancar sin HTTPS sin que nadie lo note.

## Alternativas descartadas
- **Certificado autofirmado, aceptando la advertencia del navegador:** enseña a la gente a aceptar advertencias, que
  es justo lo que hace funcionar un ataque en la red.
- **Certificado público (Let's Encrypt u otro):** necesita un dominio, internet y validar por DNS desde la planta.
- **Un proxy inverso (nginx o Caddy) delante de STR:** otro servicio que instalar y actualizar; Kestrel ya sirve
  HTTPS.

## Consecuencias
- Cada dispositivo nuevo necesita la autoridad instalada; sin ella el navegador advierte.
- Cambiar la IP del servidor o renovar el certificado pide la llave de la autoridad, que está fuera del servidor.
- El PLC y el Sizer siguen por HTTP en el 5080 hasta saber si soportan HTTPS (preguntas al mecatrónico y prueba con el
  emulador del Sizer).
- HSTS no protege mientras se entre por IP: los navegadores lo ignoran en direcciones IP (RFC 6797, 8.1). Si se usa el
  nombre del servidor, el navegador lo fija a HTTPS en todos sus puertos por un año, y abrir `http://<nombre>:5080`
  desde ese navegador deja de funcionar. El PLC y el Sizer no se afectan (no son navegadores). Para revisar el 5080 a
  mano, usar la IP o `curl`.
- Las versiones de antes de esta ADR traen una unidad de systemd sin `CAP_NET_BIND_SERVICE`: con `str.env` en el 443
  no arrancan. Por eso `str.env` se cambia después de actualizar, y `update.sh --volver` se detiene si la versión
  anterior no podría abrir el puerto configurado (docs/despliegue.md, sección 4).
