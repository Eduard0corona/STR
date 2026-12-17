# Diseño: seguridad, autenticación y autorización (versión local)

Fecha: 17 de diciembre de 2026. Estado: aprobado por el usuario el 17 de diciembre de 2026.

## Por qué

STR corre en un servidor de la planta, dentro de una red privada, pero esa red no es de confianza: cualquiera que llegue
al puerto de STR puede hoy liberar o rechazar bins, registrar lotes, mandar lecturas y pesos como si fuera el PLC y
eventos como si fuera el Sizer. Es decir, puede falsear la trazabilidad sin dejar rastro. Además, la planta pidió saber
quién libera cada bin (pregunta E3: «¿Los operadores inician sesión con usuario propio?»; respuesta del usuario, 17 de
diciembre: sí, con usuarios propios de STR y un PIN en la línea).

El objetivo es que solo personas y equipos autorizados puedan usar STR, que cada uno pueda hacer solo lo que le toca, y
que cada acción que cambia la trazabilidad quede a nombre de alguien.

## Metas

- Nadie usa el dashboard ni la API de personas sin iniciar sesión, y todo viaja por HTTPS.
- Roles con permisos claros; un usuario puede tener más de uno.
- En la pantalla táctil de la línea, Liberar y Rechazar se identifican con el PIN del operador, en segundos y con guantes.
- El PLC y el Sizer solo entran con su propia credencial, y solo a sus endpoints.
- Una bitácora de auditoría que no se puede borrar desde STR.
- Todo funciona sin internet y sin servicios aparte del servidor de STR y PostgreSQL.

## Fuera de esta versión

- Acceso desde fuera de la planta (los dueños lo querrán; va en una versión futura, con VPN y segundo factor).
- Directorio de la empresa (no hay dominio de Windows), inicio de sesión único, segundo factor.
- Gafetes o tarjetas (no hay todavía).
- Recuperar contraseña por correo.
- Cifrar la base de datos en disco.
- La API del Sizer: no tiene autenticación ni cifrado y no es nuestra (TOMRA). Solo se protege separando la red.
- La salida al ERP: su destino y formato siguen abiertos.

## Lo que no puede pasar (aunque técnicamente funcione)

- **Frenar la línea.** Liberar un bin tiene que seguir tomando segundos. Un PIN bloqueado no puede dejar la línea sin
  nadie que libere: el supervisor puede liberar con su propio PIN.
- **Perder eventos.** Un request del PLC o del Sizer rechazado por credencial tiene que verse en la vista Técnico, igual
  que hoy se ven los rechazos por formato. Nunca se descarta en silencio.
- **Seguridad que la gente evade.** Nada de contraseñas compartidas pegadas en la pantalla: la estación queda abierta y
  lo personal es el PIN.
- **Borrar historia.** Un usuario no se borra, se desactiva. La bitácora no se edita ni se borra desde STR.

## Restricciones

- Stack actual: .NET 10, minimal API, EF Core, PostgreSQL, React + TypeScript, SignalR. El dashboard lo sirve la misma
  API (mismo origen).
- Se despliega con `deploy/publish.sh` y `deploy/update.sh`, que suponen una sola cadena de migraciones
  (`migraciones.sql`) y comprueban el arranque con `/health`, `/api/overview` y `/api/status`.
- Las reglas de diseño de `CLAUDE.md` siguen: inbox con clave única, una transacción por evento, avisos de SignalR
  después del commit, integraciones detrás de puertos.
- No se sabe si el PLC puede hablar HTTPS ni mandar un header propio, ni si el Sizer acepta un callback por HTTPS.

## Enfoques considerados

| Enfoque | Qué implica | Decisión |
|---|---|---|
| **A. ASP.NET Core Identity con cookie de sesión** | Usuarios, contraseñas con hash, bloqueo y roles en la misma base; cookie segura de mismo origen; políticas por endpoint. | **Elegido.** Viene con .NET, no agrega servicios en planta, funciona sin internet y es código probado. Admite un segundo factor más adelante sin rehacer. |
| B. Servidor de identidad aparte (Keycloak u OpenIddict, con tokens) | Estándar para varias aplicaciones e inicio de sesión único. | Descartado: otro servicio que instalar, respaldar y actualizar para una sola aplicación local. |
| C. Hecho a mano | Tabla de usuarios y cookie propias. | Descartado: el manejo de contraseñas y sesiones es donde se cuelan los errores de seguridad. |

Para HTTPS: **autoridad certificadora propia de la planta** (elegida por el usuario). Descartados: certificado
autofirmado con la advertencia aceptada (enseña a ignorar alertas) y certificado público (necesita dominio e internet).

## Lo que se decidió con el usuario

- Esta versión es solo local, con HTTPS.
- Usuarios propios de STR, en su base. No hay dominio de Windows.
- En la línea: la pantalla queda abierta como estación y cada Liberar o Rechazar pide el PIN del operador.
- ASP.NET Core Identity y autoridad propia para HTTPS.
- Roles: operador, administrador y dueños, más los que se propusieron y el usuario no corrigió: supervisor de turno,
  calidad e inocuidad, y soporte técnico.
- Simulador (opción B): el supervisor registra lotes desde Operación, y el Simulador sigue en planta solo para
  administrador y soporte, y solo mientras un interruptor esté encendido.
- Habrá al menos una pantalla fija que muestra una vista todo el día sin que nadie inicie sesión.

## Diseño

### Roles y permisos

Un usuario puede tener varios roles. La estación de línea y la pantalla fija no son roles de persona: son cuentas de
dispositivo.

| Acción | Estación de línea | Pantalla fija | Operador | Supervisor | Calidad | Dueños | Soporte | Admin |
|---|---|---|---|---|---|---|---|---|
| Ver Operación (bins en revisión, resumen, tiempo real) | Sí | Si el admin la elige | Sí | Sí | Sí | Sí | Sí | Sí |
| Liberar o rechazar un bin | Con PIN de operador o supervisor | No | Sí | Sí | No | No | No | No |
| Registrar un lote (desde Operación) | No | No | No | Sí | No | No | No | No |
| Consultar trazabilidad (por bin de salida o lote) | No | No | No | Sí | Sí | Sí | Sí | Sí |
| Salud de las conexiones (parte de la vista Técnico) | No | Si el admin la elige | No | Sí | No | No | Sí | Sí |
| Resto de la vista Técnico: configuración, diagnóstico, eventos del Sizer, pesos sin lectura, rechazos del PLC, respaldo | No | No | No | No | No | No | Sí | Sí |
| Quitar una estación del latido; consultas manuales al Sizer | No | No | No | No | No | No | Sí | Sí |
| Simulador de la línea, mientras su interruptor esté encendido | No | No | No | No | No | No | Sí | Sí |
| Usuarios, roles, dispositivos y claves de equipos | No | No | No | No | No | No | No | Sí |
| Ver la bitácora de auditoría | No | No | No | No | Sí | Sí | No | Sí |

El operador casi siempre actúa desde la estación con su PIN; también puede iniciar sesión en una PC con su contraseña.
El administrador no libera bins por su rol: si también supervisa, se le asignan los dos roles.

### Cuentas y contraseñas

- ASP.NET Core Identity, con las tablas en la misma base y en la misma cadena de migraciones que el resto
  (`StrDbContext`), porque el despliegue supone un solo `migraciones.sql`.
- Contraseña: mínimo 12 caracteres, sin reglas de composición, rechazando las más comunes. Bloqueo de 15 minutos tras 5
  intentos fallidos.
- Sin correo: el administrador restablece la contraseña de otro usuario con una temporal que obliga a cambiarla al
  entrar.
- **Primer administrador y administrador olvidado:** un comando en el servidor, corrido como root, que pide la
  contraseña sin mostrarla ni dejarla en el historial. Quien es root en el servidor ya tiene la base; esto no abre nada
  nuevo.
- Los usuarios se desactivan, no se borran.

### Sesiones

- Cookie `HttpOnly`, `Secure`, `SameSite=Strict`, con prefijo `__Host-`. Mismo origen, sin CORS.
- Personas: se cierra tras 30 minutos sin uso y a las 12 horas como máximo. Solo cuenta como uso lo que hace la
  persona: los refrescos automáticos y SignalR no renuevan el plazo (decisión de Claude: si no, nunca se cerraría).
- Estación de línea: sesión de dispositivo larga (30 días, se renueva con el uso), revocable por el administrador.
- Las peticiones que cambian algo llevan protección contra CSRF además de `SameSite`.
- SignalR usa la misma cookie: sin sesión no se conecta.

### Estación de línea y PIN

- El administrador da de alta una estación con nombre (por ejemplo «Recepción 1»). Para registrar un dispositivo, el
  administrador inicia sesión en ese dispositivo y lo registra como esa estación; desde ahí el dispositivo queda con la
  sesión de estación.
- La estación solo ve Operación. Al tocar Liberar o Rechazar, el operador elige su nombre en una lista de botones grandes
  y escribe su PIN en un teclado numérico grande. La lista es la de operadores y supervisores activos.
- PIN de 6 dígitos, guardado con hash como una contraseña. Lo pone el administrador y el usuario lo cambia en su perfil.
- 5 PIN fallidos seguidos bloquean el PIN de ese usuario 15 minutos. El bloqueo es por usuario, nunca de la estación:
  los errores de otros no pueden dejar al supervisor sin liberar, y un bin en revisión detiene la línea. Si una estación
  suma 10 PIN fallidos en 10 minutos, la vista Técnico lo marca en rojo y queda en la bitácora, pero la estación sigue
  funcionando (decisión de Claude). Con 6 dígitos y 5 intentos cada 15 minutos por usuario, probar PIN no es práctico.
- El PIN solo sirve desde una estación registrada; desde una PC el operador usa su contraseña.

### Pantalla fija

- Cuenta de dispositivo como la estación, registrada igual por el administrador, con la misma sesión larga y revocable.
- Solo lectura: no tiene botones ni PIN, y no puede copiar el diagnóstico.
- El administrador elige qué muestra, entre Operación y la salud de las conexiones (decisión de Claude: lo demás de la
  vista Técnico trae configuración y detalles que no deben quedar a la vista de cualquiera que pase).
- Se actualiza sola por SignalR y refrescos, como hoy; su sesión no vence por falta de uso.

### Equipos: PLC y Sizer

- **PLC:** el administrador crea una clave por estación del PLC. Se muestra una sola vez, se guarda con hash y se puede
  revocar. El PLC la manda en un header en cada request. La clave está ligada a su estación: si el `station` del request
  no es el de la clave, se rechaza. Hay que confirmar con el mecatrónico que el PLC puede mandar un header (pregunta
  nueva para la lista M).
- **Sizer:** su callback no puede mandar headers, así que la clave va en la ruta del callback. STR necesita la URL
  completa en cada `Subscribe` y `UnSubscribe`, así que la clave del Sizer **no** va en la pantalla de claves ni se
  guarda con hash: vive dentro de `Sizer__CallbackUrl`, en `/etc/str/str.env`, como la contraseña de la base. STR la
  compara en tiempo constante y los logs, el diagnóstico y la vista Técnico la enmascaran. Para cambiarla se edita
  `str.env` y se reinicia STR: al apagar da de baja la URL vieja y al arrancar suscribe la nueva, solo si
  `Sizer:SubscribeOnStartup` está encendida; si está apagada, STR no llama al Sizer y la suscripción la hace quien la
  hace hoy (decisión de Claude: no agrega llamadas al Sizer ni llaves que respaldar).
- Un request sin clave o con clave equivocada se rechaza con `401` y se registra como los rechazos de hoy, visible en la
  vista Técnico. STR no guarda el cuerpo de esos requests para meterlos después: sería una entrada que se salta la clave.
- **El PLC ante un `401`:** el contrato v1 agrega el `401` y propone que el PLC lo trate como el `503`: guardar en su
  CSV y reenviar cuando se corrija la clave, porque el problema es la credencial y no el contenido. Hay que confirmarlo
  con el mecatrónico (pregunta nueva para la lista M) (decisión de Claude).
- Las claves se exigen desde el principio. Un interruptor de configuración permite aceptar sin clave durante la puesta en
  marcha; mientras esté encendido, la vista Técnico pone al PLC o al Sizer en rojo.
### Simulador de la línea (opción B, elegida por el usuario)

- Hoy la vista «Simulador de la línea» está en todas las compilaciones y se dejó en planta a propósito durante la puesta
  en marcha (`docs/despliegue.md`, sección 7); solo `/api/sim/pack-complete` es exclusivo de `Development`. Es la única
  forma de registrar lotes desde el dashboard, y sus pasos de PLC van del navegador a `/integrations/*`.
- **Registrar lote** pasa a Operación, para el supervisor. Ya no depende del Simulador.
- El Simulador sigue en planta solo para administrador y soporte, y solo mientras el interruptor de configuración
  `Simulator:Enabled` esté encendido. Viene apagado. Mientras esté encendido, la vista Técnico lo marca en rojo, porque
  lo que manda se liga con datos reales.
- Sus pasos de PLC dejan de ir del navegador a `/integrations/*`: van por HTTPS a endpoints del dashboard que piden
  sesión y rol, y STR los mete por el mismo camino que un request del PLC (inbox con clave única), como la estación
  `simulador`. Ninguna clave del PLC llega al navegador.
- Hace lo mismo que hoy en planta, nada más: `/api/sim/pack-complete` sigue solo en `Development` (decisión de Claude:
  no ampliar lo que el Simulador puede hacer con datos reales).
- Cada paso del Simulador queda en la bitácora a nombre de quien lo usó.

### Puertos y HTTPS

- **Puerto 443 (HTTPS):** dashboard, `/api` y SignalR. El servicio corre como `str`, así que necesita permiso para usar
  el puerto 443 (`AmbientCapabilities=CAP_NET_BIND_SERVICE` en systemd).
- **Puerto de integraciones (HTTP, hoy 5080):** solo `/integrations/*` y `/health`. Todo lo demás responde `404` en ese
  puerto. El firewall del servidor solo lo abre a las IP del PLC y del Sizer (la documentación da las reglas). Si el PLC y
  el Sizer resultan capaces de HTTPS, se mueven a 443 después.
- Encabezados de seguridad en HTTPS: HSTS, política de contenido estricta (todo es del mismo origen),
  `X-Frame-Options: DENY`, `Referrer-Policy`, `X-Content-Type-Options`.
- Límite de intentos en el inicio de sesión y en el PIN; límite de tamaño de los requests de integraciones.
- En producción no se muestran detalles de errores.

### Autoridad certificadora propia

- Un script de despliegue crea la autoridad de la planta y emite el certificado del servidor, con la IP del servidor y,
  si hay, su nombre. El certificado queda legible solo para root y el grupo `str`.
- La llave privada de la autoridad no debe quedarse en el servidor: el script indica sacarla a un medio externo
  guardado; se necesita para renovar o reemitir.
- La documentación explica cómo instalar la autoridad en Windows, Android y iPad, una vez por dispositivo.
- Certificado del servidor válido por 2 años. La vista Técnico agrega «Certificado»: amarillo 30 días antes de vencer,
  rojo vencido, como la tarjeta del respaldo.
- Si cambia la IP del servidor, hay que reemitir el certificado; la documentación lo dice.

### Auditoría

- Tabla de bitácora, solo de inserción: quién (usuario y, si aplica, estación), rol, acción, objeto, resultado, hora e
  IP.
- Se registra: inicio y cierre de sesión, intentos fallidos de contraseña y PIN, bloqueos, cada liberación y rechazo,
  registro de lotes, cada paso del Simulador, cambios de usuarios, roles, PIN, dispositivos y claves de equipos, y
  requests de equipos rechazados por credencial.
- La liberación y el rechazo ya guardan quién lo hizo en el bin (`ReviewedBy`). Ahora ese valor sale del usuario
  autenticado (su nombre de usuario, que no cambia) y no del cuerpo de la petición, como hoy.
- La bitácora se ve en una pantalla para los roles con permiso. STR no tiene acción para editarla ni borrarla.

### Lo que cambia en el despliegue

- `deploy/update.sh` comprueba hoy el arranque con `/api/overview` y `/api/status`, que ahora piden sesión. Necesita un
  endpoint de salud sin sesión que solo responda desde `localhost` y diga si alcanza la base y qué versión corre.
- Nuevas claves en `str.env` (rutas del certificado, puertos). `update.sh` ya avisa de claves nuevas; la sección 4 de
  `docs/despliegue.md` dice qué hacer en una instalación existente, incluido crear el primer administrador y las claves
  de equipos antes de exigirlas.
- `docs/pruebas/volumen/medir-volumen.ps1` llama a la API: en desarrollo necesitará iniciar sesión o un usuario de
  prueba.

### Pantallas nuevas del dashboard

- Inicio de sesión, y cambio de contraseña obligatorio cuando es temporal.
- Menú de usuario: nombre, roles, cambiar contraseña y PIN, cerrar sesión.
- Las vistas y botones se muestran según el rol; el servidor revisa el permiso de todos modos.
- Modo estación: Operación con la lista de nombres y el teclado de PIN, pensados para guantes.
- Modo pantalla fija: la vista que eligió el administrador, sin botones.
- «Registrar lote» en Operación, para el supervisor.
- Administración: usuarios, roles, dispositivos (estaciones de línea y pantallas fijas) y claves de equipos del PLC.
- Bitácora de auditoría, con filtros por usuario, acción y fecha.

## Preguntas que quedan abiertas con otros

- **Mecatrónico:** si el PLC puede mandar un header propio y si puede hablar HTTPS.
- **Sizer:** si acepta un callback por HTTPS (se puede probar con el emulador del usuario).
- **Planta:** la IP fija del servidor, y quiénes serán los administradores.

## Lo que queda al constructor

- Cómo se organizan las políticas en el código, los nombres de tablas y endpoints, y cómo se prueban.
- Cómo se hashean las claves de equipos y cómo se enmascara la clave del Sizer en los logs.
- Si en `Development` el interruptor del Simulador viene encendido.
- El orden de construcción, siempre con pruebas y sin romper el despliegue actual.
