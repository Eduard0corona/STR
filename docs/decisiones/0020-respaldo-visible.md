# 0020. El respaldo, visible en la vista Técnico

**Estado:** aceptada (15 de diciembre de 2026).

## Contexto
`str-backup.timer` respalda la base cada noche (ADR 0015). Si el respaldo falla, el servicio queda en `failed` y solo
se ve con `systemctl --failed` o `journalctl -u str-backup`, que nadie revisa en planta. STR guarda la trazabilidad y
no borra historial: un respaldo que deja de hacerse sin que nadie se entere es el riesgo de perderla toda.

## Decisión
- **STR mira la carpeta de respaldos** (`Backup:Directory`, en planta `/var/backups/str`) y la vista Técnico agrega
  «Respaldo» a la salud de las conexiones:
  - **Verde:** el último respaldo tiene menos de `Backup:MaxAgeHours` (26 h, por omisión). Dice cuál es, su tamaño y
    cuántos hay.
  - **Rojo:** el último es más viejo, o no se puede leer la carpeta. Dice dónde ver el error del respaldo. También
    si el último tiene fecha de más de 5 min en el futuro: un reloj adelantado la noche del respaldo deja un archivo
    que siempre sería el más nuevo y taparía cualquier falla posterior.
  - **Amarillo:** todavía no hay ninguno.
  - **Gris:** `Backup:Directory` está vacío, como en desarrollo.
- **Basta con la hora del último archivo.** `deploy/backup.sh` escribe el respaldo aparte y lo renombra al final, así
  que uno que falla no deja archivo con nombre de respaldo. STR cuenta solo los `str-*.dump` y nunca abre uno.
- **No depende de la base.** El aviso sigue aunque la base no responda, que es cuando más importa tener un respaldo.
- **La carpeta es de `postgres` con grupo `str`, permisos 750.** El servicio de STR corre como `str` y necesita
  listarla. Eso le da acceso de lectura a los respaldos, pero `str` ya es dueño de la base y la lee entera.

## Alternativas descartadas
- **Que `backup.sh` registre cada corrida en una tabla:** diría también por qué falló, pero acopla el script al esquema,
  y si la base está caída tampoco podría registrar la falla. El motivo ya está en `journalctl -u str-backup`.
- **Leer `systemctl` desde STR:** depende de systemd y de permisos sobre las unidades; no funciona igual en desarrollo
  ni en un contenedor.

## Consecuencias
- Una instalación que ya existe necesita `sudo chgrp str /var/backups/str` y `Backup__Directory` en
  `/etc/str/str.env` (docs/despliegue.md, sección 4). Sin la línea, el respaldo sale en gris; sin el grupo, en rojo
  con el motivo.
- No se ve si el respaldo se copió fuera del servidor: eso depende de E12.
