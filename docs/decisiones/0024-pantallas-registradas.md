# 0024. Pantallas registradas de la planta, sin PIN

**Estado:** aceptada y construida el 23 de diciembre de 2026. Probada en un contenedor y en el navegador, no en planta.

## Contexto
El diseño de seguridad del 17 de diciembre de 2026 dejó la fase 3 para la línea: una estación registrada donde el
operador liberaba o rechazaba un bin en revisión con su nombre y un PIN de 6 dígitos, y una pantalla fija que solo
mostraba. Se escribió cuando esas decisiones se tomaban en la vista Operación de STR.

Desde la ADR 0023 un bin en revisión se libera o se rechaza con el botón del panel de Rochin, y Operación ya no tiene
botones. Registrar lotes pide el rol Supervisor (ADR 0022). En la línea ya no queda nada que el operador tenga que
hacer en STR: lo que hace falta es que la PC o el monitor de la línea muestre Operación, o la salud, sin que alguien
inicie sesión con su contraseña y sin que la sesión se cierre a los 30 minutos.

## Decisión
- **Se construyen las pantallas, sin PIN** (decisión del usuario, 23 de diciembre de 2026). El PIN solo serviría para
  registrar lotes desde la línea, y eso lo hace un supervisor con su sesión.
- **Un administrador da de alta cada pantalla** en Usuarios, «Pantallas de la planta», con un nombre único (como la
  reconocen en la planta: «Recepción 1») y lo que muestra: Operación, Salud o las dos. Ninguna ve Trazabilidad,
  Técnico, Usuarios, Bitácora ni el Simulador, y ninguna cambia nada.
- **Se registra desde el navegador de esa PC**: el administrador entra con su usuario y usa «Registrar este navegador».
  Su sesión se cambia por la de la pantalla, así que quien use la PC después no queda como administrador.
- **La sesión de la pantalla no vence por falta de uso**, solo a los 30 días (`SessionRules.DeviceMaximum`, como lo
  fijó el diseño). Es persistente: sobrevive a cerrar el navegador y a reiniciar la PC. A los 30 días la pantalla
  muestra el inicio de sesión y un administrador la vuelve a registrar.
- **Revocar la saca en su siguiente consulta**: en cada request STR revisa que la pantalla no esté revocada, como revisa
  que una persona siga activa, y cierra su tiempo real (`HubSessions`). Una pantalla no se borra: se revoca, y la
  bitácora sigue diciendo cuál fue.
- **La pantalla entra con un rol por vista** (`Pantalla:operacion`, `Pantalla:salud`), que las políticas aceptan como a
  un rol de persona: `ViewOperation` (el overview y el tiempo real) y `Health`.
- **`GET /api/health` da solo el nombre y el color de cada componente**, sin su mensaje, configuración, huecos ni
  rechazos del PLC (decisión del usuario, 23 de diciembre): el mensaje de Técnico lleva la URL del callback, la carpeta
  de respaldos, la ruta del certificado y errores internos, y se vería en el monitor de la línea. Lo usan las pantallas
  de salud, y también puede usarlo un supervisor. El detalle sigue en `/api/status`, de Soporte y Admin.
- **La bitácora anota** el alta, el registro en un navegador y la revocación, con el administrador y la pantalla.

## Consecuencias
- Una cookie de pantalla robada sirve hasta que se revoca o pasan 30 días. Da solo lectura de Operación o de la salud,
  lo mismo que se ve en el monitor de la línea.
- Una pantalla registrada en varios navegadores (porque se usó «Registrar este navegador» más de una vez) es una sola
  pantalla: revocarla los saca a todos.
- Con la base caída, una pantalla de salud sigue mostrando la base en rojo: para `/api/health`, como para `/api/status`,
  STR confía en la cookie cuando no puede revisar la pantalla.
- El riesgo que la ADR 0022 aceptaba «hasta la fase 3», que alguien bloquee 15 minutos a un usuario con 5 intentos
  desde la red, ya no afecta a la línea: las pantallas no usan contraseña. Sigue para quien entra con su usuario.
- Queda del diseño la fase 4: claves del PLC y del Sizer, y el 5080 solo para integraciones.
