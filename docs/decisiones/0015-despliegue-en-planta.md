# 0015. Despliegue en planta con systemd, una API que sirve el dashboard y respaldo diario

**Estado:** aceptada (4 de diciembre de 2026). Los supuestos marcados como PROVISIONAL dependen de la planta.

## Contexto
STR se despliega en Linux, en un servidor de la planta. Hasta ahora solo estaba documentado cómo aplicar las
migraciones: no había cómo arrancar STR como servicio, la API no servía el dashboard compilado y no había respaldos.
Del servidor no se sabe todavía la distribución ni la arquitectura, ni si habrá uno de respaldo (E12).

## Decisión
- **Un servicio de systemd** (`deploy/systemd/str-api.service`) corre la API como el usuario `str`, con la
  configuración en `/etc/str/str.env` (fuera del repositorio, porque lleva la contraseña de la base). Reinicia si
  falla, deja de intentar tras 5 fallos en 5 minutos y da 120 s para apagar, porque al darse de baja del Sizer las
  llamadas van espaciadas (ADR 0014): la API se da pausa × eventos + 20 s, 40 s con los valores por defecto.
- **La API se publica autocontenida** (`deploy/publish.sh`, `linux-x64` por defecto): no hace falta instalar .NET en
  el servidor, igual que el bundle de migraciones (ADR 0009).
- **La misma API sirve el dashboard compilado** cuando se configura `Web:Root`. Queda en el mismo origen que la API y
  SignalR: sin CORS y sin otro servidor web que instalar y mantener. Si `Web:Root` no tiene el dashboard, la API no
  arranca. En desarrollo no se configura y lo sigue sirviendo Vite.
- **Logs a journald** con el formato `systemd` del logger de consola de .NET: cada línea con su nivel, sin escribir
  archivos propios.
- **Respaldo diario** con `pg_dump` en formato custom (`deploy/backup.sh` y `str-backup.timer`), con 30 días de
  retención. Se escribe aparte y se renombra al final, así que un respaldo a medias nunca queda con nombre de
  respaldo.

## Alternativas descartadas
- **Docker en planta.** Agrega un motor de contenedores que alguien tiene que mantener en el servidor, sin ganar nada
  con un solo servicio. Se puede reconsiderar si la planta ya usa contenedores.
- **nginx delante para el dashboard.** Otro servidor que configurar, y SignalR por WebSocket a través del proxy, a
  cambio de nada mientras todo vive en la red de planta y sin TLS.

## Consecuencias
- Instalar y actualizar está en [despliegue.md](../despliegue.md). Cada actualización detiene STR unos minutos; el
  Sizer guarda los eventos que no pudo entregar y STR recupera lo que falte. Qué hace el PLC mientras tanto está por
  confirmar (M4).
- El dashboard queda abierto en la red de planta hasta que haya usuarios y roles (E3).
- Los respaldos quedan en el mismo servidor; copiarlos fuera depende de la planta (E12).
- Restaurar un respaldo pierde lo que mandó el PLC después y, con la suscripción al Sizer encendida, liga los packs
  que se recuperan del Sizer con bins equivocados. Cómo conciliarlo está pendiente ([despliegue.md](../despliegue.md),
  «Respaldos»).
- El panel «Simulador de la línea» también aparece en el dashboard de planta y lo que manda entra a la base real.
  Se deja mientras se configura la planta, pero no se usa en cuanto pase fruta real, porque sus eventos se ligan con
  los packs, bins y pesos reales. Se quita antes de salir a producción ([despliegue.md](../despliegue.md),
  «Pendiente»).
- Probado en un contenedor, no en el servidor de planta: el paquete de `publish.sh`, la API en `Production` con el
  dashboard, el apagado con SIGTERM, el respaldo con su retención y la restauración. Las unidades pasan
  `systemd-analyze verify`, pero no se arrancaron con systemd. `DashboardFiles` tiene además pruebas automáticas:
  falla si `Web:Root` no tiene `index.html`, manda `index.html` sin caché y sin `Web:Root` no sirve nada. Que
  `Program.cs` lo llame antes de arrancar solo se probó en el contenedor.
