# 0022. Usuarios, roles y bitácora con ASP.NET Core Identity

**Estado:** aceptada (17 de diciembre de 2026).

## Contexto
Hasta ahora el dashboard estaba abierto para quien llegara a STR desde la red de planta, y el nombre de quien liberaba
un bin lo mandaba el navegador en el cuerpo del request (E3). La red de planta es privada pero no de confianza: alguien
podría liberar bins, registrar lotes o leer la trazabilidad. El diseño de seguridad
(`docs/superpowers/specs/2026-12-17-seguridad-design.md`) pide usuarios propios de STR, roles y una bitácora de quién
hizo qué. La planta no tiene dominio de Windows. Esta es su fase 2; necesita la 1 (HTTPS, ADR 0021).

## Decisión
- **ASP.NET Core Identity** con sus tablas en `StrDbContext` (`users`, `roles`, `user_roles`…), en la misma cadena de
  migraciones que el resto. Usuarios con `long` como id, nombre para mostrar y `IsActive`. Nadie se borra: se
  desactiva, y la bitácora sigue diciendo quién fue.
- **Cookie de mismo origen** `__Host-str` (`HttpOnly`, `SameSite=Strict`, `Secure`): el dashboard, la API y SignalR los
  sirve la misma API, así que no hay CORS ni tokens en el navegador. Además, todo lo que cambia algo en `/api` y `/auth`
  exige el header `X-STR-Request: 1`, que un formulario de otro sitio no puede mandar.
- **Sesión de persona: 30 minutos sin uso y 12 horas como máximo.** Los refrescos automáticos del dashboard mandan
  `X-STR-Background: 1` y no cuentan como uso; si contaran, una pestaña abierta en Técnico no cerraría nunca.
  `Auth:PersonIdleMinutes` acorta la inactividad para probarla; un valor mayor que 30 se ignora.
- **En cada request se revisa al usuario en la base**: si está desactivado, la sesión se cierra; si cambió su sello de
  seguridad (roles nuevos), la sesión toma los datos nuevos sin volver a entrar. La cookie lleva además una huella de
  la contraseña (16 caracteres de un SHA-256 del hash): si la contraseña cambió, la sesión se cierra, salvo la que hizo
  el cambio, que se emite de nuevo. Así una cookie robada no sobrevive a un cambio de contraseña. Es una consulta por
  llave primaria, en una red local con pocos usuarios.
- **Las llaves que cifran la cookie** van a `/var/lib/str/keys` (`StateDirectory=str` en la unidad, 0700;
  `DataProtection:KeysDirectory` lo cambia). En memoria, cada reinicio cerraría todas las sesiones.
- **Contraseña:** 12 caracteres o más, sin reglas de composición, rechazando las 10 000 más comunes, las que llevan el
  nombre de usuario y las de un solo carácter repetido. **Bloqueo:** 5 intentos fallidos, 15 minutos, también al
  cambiar la contraseña con la actual equivocada. Además, 10 intentos de inicio de sesión por minuto por IP. Mientras
  no hay bloqueo, el mensaje y el tiempo de respuesta son los mismos para usuario y contraseña. El bloqueo contesta `423`
  («Demasiados intentos fallidos»), que el usuario decidió mantener (22 de diciembre de 2026): el operador bloqueado
  sabe qué pasa. Para que no diga qué usuarios existen, un nombre que no existe o está desactivado se bloquea igual, en
  memoria (`UnknownUserLockout`, 26 de diciembre de 2026): 401 cuatro veces, `423` al quinto intento y durante 15
  minutos, con las mismas cuentas de Identity. De un usuario desconocido, la
  bitácora no guarda lo escrito: a veces es la contraseña en el campo equivocado.
- **Roles y qué ve cada uno** (`Str.Api.Security.Policies`; el dashboard oculta lo demás, pero quien decide es la API):

  | Rol | Ve | Puede |
  |---|---|---|
  | Operador | Operación | Solo consultar: los bins en revisión se deciden en el panel de Rochin (ADR 0023) |
  | Supervisor | Operación, Trazabilidad | Registrar lotes |
  | Calidad | Operación, Trazabilidad, Bitácora | Solo consultar |
  | Dueños (`Duenos`) | Operación, Trazabilidad, Bitácora | Solo consultar |
  | Soporte | Operación, Trazabilidad, Técnico, Simulador | Quitar estaciones del latido |
  | Admin | Todo, más Usuarios | Administrar usuarios |

  Un usuario puede tener varios roles. Siempre queda al menos un administrador activo: quitarle el rol o desactivar al
  último responde `409`. La revisión va dentro de la transacción, con un bloqueo de PostgreSQL, para que dos
  administradores que se quitan el rol a la vez no dejen cero.
  El diseño da al Supervisor la salud de las conexiones; hoy solo la ve la vista Técnico (Soporte y Admin). La
  política `Health` queda definida para cuando la salud tenga su propia vista.
- **Bitácora** (`audit_log`): inicio y cierre de sesión, intentos fallidos, bloqueos, cambios de contraseña, lotes
  registrados y todo cambio de usuarios. Un trigger de PostgreSQL rechaza `UPDATE` y `DELETE`; no detiene `TRUNCATE`
  ni a quien sea dueño de la tabla, que puede quitar el trigger. Protege de errores y de la aplicación, no del
  administrador de la base. La entrada de un lote registrado va en la misma transacción que el registro. Las
  liberaciones y los rechazos no pasan por la bitácora: se deciden en el panel de Rochin (ADR 0023), y quién decidió
  queda en el bin y en `reception_decisions`.
- **El primer administrador se crea en el servidor**, con `deploy/admin.sh crear`, que corre la API en modo comando
  con la configuración de `/etc/str/str.env`. `admin.sh restablecer` recupera a un administrador que olvidó su
  contraseña. Los demás usuarios se crean en el dashboard con una contraseña temporal que hay que cambiar al entrar.
- **Las personas, por HTTPS.** Con `Auth:RequireHttps` (por omisión) y HTTPS configurado, lo que llega por HTTP y no es
  `/integrations/*` ni `/health` va a HTTPS (`307`); un `POST` se rechaza (`400`) en vez de redirigirse, para no
  reenviar una contraseña que ya viajó en claro. Sin HTTPS configurado no hay a dónde mandar, y nadie puede entrar.
- **`/health/ready`**, solo desde el mismo servidor y sin sesión, dice si STR alcanza la base y qué versión corre: lo
  usa `update.sh`, porque `/api` ya pide sesión.

## Consecuencias
- Nadie entra al dashboard hasta que se crea el primer administrador. Sin HTTPS nadie puede entrar: la cookie es
  `Secure`.
- Las integraciones (`/integrations/*`) siguen sin credencial: el PLC y el Sizer no cambian. Las claves de equipos son
  la fase 4. Mientras tanto, los pasos del Simulador entran por ahí.
- En la línea, una pantalla registrada muestra Operación sin que nadie inicie sesión (ADR 0024, sin PIN).
- Registrar lotes pide el rol Supervisor, y se hace en el panel «Registrar lote» de Operación, que solo ve ese rol
  (23 de diciembre de 2026). El paso 0 del Simulador sigue ahí mientras exista el Simulador, con el mismo permiso.
- SignalR revisa la sesión al conectar, y un WebSocket abierto ya no vuelve a pasar por ahí. Por eso STR anota cada
  conexión del hub con su usuario (`HubSessions`) y, al desactivarlo, cambiarle los roles o darle una contraseña
  temporal, cierra las suyas en cuanto se confirma el cambio (decisión del usuario del 23 de diciembre de 2026). El
  dashboard vuelve a conectarse solo, y la sesión se revisa otra vez al entrar. Lo que no cierra: que la sesión venza
  por inactividad o a las 12 h; esa conexión sigue hasta que el dashboard hace su siguiente consulta, que da 401.
- Desde la red, cualquiera que conozca un nombre de usuario puede bloquearlo 15 minutos con 5 intentos, por ejemplo a
  un supervisor al empezar el turno. Se aceptó hasta la fase 3 (decisión del 18 de diciembre de 2026); con las
  pantallas registradas (ADR 0024) la línea ya no depende de una contraseña, pero quien entra con su usuario sigue
  expuesto. Si después hace falta, las opciones son bloquear por dispositivo y usuario o una espera creciente.
- La bitácora crece sin límite. A unos cientos de filas por día, no pesa frente a los eventos del Sizer.
