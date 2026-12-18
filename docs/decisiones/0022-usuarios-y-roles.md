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
  seguridad (roles nuevos, contraseña restablecida), la sesión toma los datos nuevos sin volver a entrar. Es una
  consulta por llave primaria, en una red local con pocos usuarios.
- **Contraseña:** 12 caracteres o más, sin reglas de composición, rechazando las 10 000 más comunes, las que llevan el
  nombre de usuario y las de un solo carácter repetido. **Bloqueo:** 5 intentos fallidos, 15 minutos. Además, 10
  intentos de inicio de sesión por minuto por IP. El mensaje de error es el mismo para usuario y contraseña.
- **Roles y qué ve cada uno** (`Str.Api.Security.Policies`; el dashboard oculta lo demás, pero quien decide es la API):

  | Rol | Ve | Puede |
  |---|---|---|
  | Operador | Operación | Liberar y rechazar bins |
  | Supervisor | Operación, Trazabilidad | Liberar y rechazar bins, registrar lotes |
  | Calidad | Operación, Trazabilidad, Bitácora | Solo consultar |
  | Dueños (`Duenos`) | Operación, Trazabilidad, Bitácora | Solo consultar |
  | Soporte | Operación, Trazabilidad, Técnico, Simulador | Quitar estaciones del latido |
  | Admin | Todo, más Usuarios | Administrar usuarios |

  Un usuario puede tener varios roles. Siempre queda al menos un administrador activo: quitarle el rol o desactivar al
  último responde `409`.
- **Bitácora** (`audit_log`): inicio y cierre de sesión, intentos fallidos, bloqueos, cambios de contraseña,
  liberaciones, rechazos, lotes registrados y todo cambio de usuarios. Un trigger de PostgreSQL rechaza `UPDATE` y
  `DELETE`. La entrada de una liberación va en la misma transacción que la liberación.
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
- El operador en la línea todavía entra con usuario y contraseña; el PIN en la estación es la fase 3.
- Registrar lotes pide el rol Supervisor. Hoy solo se registran desde el Simulador, que ven Soporte y Admin: para usarlo
  hace falta además el rol Supervisor, hasta que la fase 3 lleve el registro de lotes a Operación.
- La bitácora crece sin límite. A unos cientos de filas por día, no pesa frente a los eventos del Sizer.
