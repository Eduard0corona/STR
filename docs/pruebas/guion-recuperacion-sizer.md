# Guion: recuperación del Sizer con el simulador

Para probar contra el simulador lo que cambió en el PR #16 (ADR 0017) y cerrar lo que quedó sin confirmar el 3 de
diciembre. Los resultados van en una carpeta nueva de `docs/pruebas/`, con la fecha, como la de esa prueba.

Qué se comprueba:

| # | Qué | Por qué |
|---|---|---|
| A | Con el callback bloqueado desde el arranque, los eventos entran por la recuperación | Fue lo que falló el 8 de diciembre |
| B | Al abrir el callback no se pierde ningún evento del hueco | El BLOCKER que corrigió el PR #16 |
| C | Con el callback bien, STR no le pide al Sizer lo que ya llegó | El MAJOR del PR #16; cuida al Sizer |
| D | Si `GetEvents` incluye sus extremos (T2) | Pregunta abierta desde el 3 de diciembre |
| E | Un evento de lote traído por `GetEvents` trae `BatchGuid` (y `Stage`) | Supuesto del ADR 0014 |

Tiempo: una hora, más o menos.

## 0. Preparación

En la laptop, con STR actualizado a `main`:

1. **Una base de prueba vacía,** para probar la instalación nueva sin tocar la base de desarrollo:

   ```powershell
   docker compose exec postgres createdb -U str str_prueba
   ```

2. **La configuración de la prueba,** en la misma ventana donde vas a arrancar STR:

   ```powershell
   $env:ConnectionStrings__Str = "Host=localhost;Port=5432;Database=str_prueba;Username=str;Password=str_dev"
   $env:Sizer__BaseUrl = "http://172.16.50.177:8001/"
   $env:Sizer__CallbackUrl = "http://172.16.50.130:5080/integrations/sizer/events"
   $env:Sizer__SubscribeOnStartup = "true"
   $env:Sizer__ResubscribeMinutes = "2"
   ```

   `ResubscribeMinutes` en 2 es solo para no esperar 10 minutos en cada paso. **Solo con el simulador, nunca con el
   Sizer real.** La base `str_prueba` y estas variables viven solo en esa ventana; no cambian `appsettings.json`.

3. **El simulador del Sizer** corriendo, con un lote y fruta, de modo que se completen packs.

4. Para seguir el log, arranca STR como siempre, guardándolo también en un archivo:

   ```powershell
   dotnet run --project src/Str.Api *>&1 | Tee-Object -FilePath prueba-str.log
   ```

   En desarrollo STR aplica las migraciones al arrancar, así que crea las tablas en `str_prueba` la primera vez.

Consultas que se usan en varios pasos, desde la carpeta del repositorio:

```powershell
# Huecos: si count = max - min + 1, no falta ningún PackComplete entre el primero y el último.
docker compose exec postgres psql -U str -d str_prueba -c "SELECT min(source_sequence), max(source_sequence), count(*) FROM inbox_messages WHERE source = 'sizer' AND event_type = 'PackComplete';"

# Cuáles faltan, si faltan.
docker compose exec postgres psql -U str -d str_prueba -c "SELECT s AS falta FROM generate_series((SELECT min(source_sequence) FROM inbox_messages WHERE source = 'sizer' AND event_type = 'PackComplete'), (SELECT max(source_sequence) FROM inbox_messages WHERE source = 'sizer' AND event_type = 'PackComplete')) s WHERE s NOT IN (SELECT source_sequence FROM inbox_messages WHERE source = 'sizer' AND event_type = 'PackComplete' AND source_sequence IS NOT NULL);"

# El cursor de la recuperación de cada tipo de evento.
docker compose exec postgres psql -U str -d str_prueba -c "SELECT event_type, last_sequence, inbox_watermark, updated_at FROM inbox_recovery_cursors ORDER BY event_type;"
```

## A. Instalación nueva con el callback bloqueado

1. En PowerShell **como administrador**, bloquea el puerto 5080 de la laptop (una regla de bloqueo gana sobre la que
   permite):

   ```powershell
   New-NetFirewallRule -DisplayName "STR prueba bloqueo" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Block
   ```

2. Arranca STR (paso 0.4). En el log, para cada uno de los 4 eventos debe salir, en este orden: `GetLastEventId`,
   `Subscribe` y otra vez `GetLastEventId`, con al menos 5 s entre llamadas.
3. Revisa el cursor: las 4 filas, con `last_sequence` igual al último id que tenía el Sizer.
4. En la vista Técnico, la tarjeta del Sizer en amarillo: «Suscrito, pero no ha llegado ningún evento por el
   callback».
5. Espera dos sincronizaciones (unos 4 minutos) con el simulador completando packs.

**Esperado:**
- En el log, `Recuperados N eventos PackComplete del Sizer` en las sincronizaciones después de la primera.
- En «Eventos del Sizer» aparecen esos `PackComplete`.
- La tarjeta dice que los eventos solo llegan por la recuperación.
- La consulta de huecos: `count = max - min + 1`.
- El primer `PackComplete` guardado es el siguiente al `last_sequence` inicial: no entró el historial.

**Captura:** las líneas del arranque, la tarjeta, el resultado de las tres consultas.

## B. Abrir el callback con STR corriendo

1. Sin detener STR, quita el bloqueo (como administrador):

   ```powershell
   Remove-NetFirewallRule -DisplayName "STR prueba bloqueo"
   ```

2. En el log empiezan a salir `POST /integrations/sizer/events`. Anota el `Id` del primer `PackComplete` que llega por
   ahí (en «Eventos del Sizer» se ve el id del Sizer).
3. Espera la siguiente sincronización.

**Esperado:**
- La consulta de huecos sigue en `count = max - min + 1`: los eventos entre la última recuperación y el primer
  callback entraron por la recuperación. Es el caso que perdía eventos antes del PR #16.
- Si el Sizer reenvió por su cuenta los callbacks que no pudo entregar, también está bien: el inbox descarta lo
  repetido. Anota si lo hizo (se ve en el log: varios `POST` seguidos al quitar el bloqueo).
- La tarjeta pasa a verde: «recibiendo por el callback».

**Captura:** el resultado de las consultas, la tarjeta, el log de esa sincronización.

## C. Con el callback bien, no pedir lo que ya llegó

1. Deja correr dos o tres sincronizaciones más con el callback funcionando.
2. En el log, en cada sincronización, mira qué llamadas salen para `PackComplete`.

**Esperado:**
- `Subscribe` y `GetLastEventId`, pero **no** `GetEvents`: lo que hay hasta el último id ya llegó por el callback.
  El log oculta la query de `GetEvents`, así que basta con ver si la línea aparece.
- El cursor de `PackComplete` avanza en cada sincronización (consulta del cursor).
- Si aparece un `GetEvents` con el callback bien, apunta la hora: puede ser un hueco real (un callback que el Sizer no
  entregó) o que los ids de ese tipo no son seguidos. En los dos casos no se pierde nada, solo se pide de más.

**Captura:** el log de dos sincronizaciones y el cursor antes y después.

## D. T2: ¿`GetEvents` incluye sus extremos?

Con STR **detenido** (Ctrl+C), para no encimar llamadas al Sizer, que atiende una a la vez. Deja al menos 5 s entre
una llamada y otra.

```powershell
$last = Invoke-RestMethod "http://172.16.50.177:8001/SizerEventService/api/GetLastEventId?event=PackComplete"
$last
Start-Sleep -Seconds 6
$from = $last - 3
Invoke-RestMethod "http://172.16.50.177:8001/SizerEventService/api/GetEvents?event=PackComplete&from=$from&to=$last" |
  ConvertTo-Json -Depth 6 | Tee-Object -FilePath t2-getevents.json
```

**Esperado:** si la respuesta trae los ids `from` y `last`, incluye los dos extremos. Si `GetLastEventId` viene
envuelto en un objeto, copia lo que responda tal cual.

**Captura:** `$last`, `$from` y `t2-getevents.json`.

## E. Un evento de lote por `GetEvents`

1. En el simulador, cambia de lote para que salgan `BatchChangeStarted`, `BatchChange` y `BatchStageChanged`.
2. Con STR detenido, y 5 s entre llamadas, pide cada uno por `GetEvents` alrededor de su último id:

   ```powershell
   foreach ($e in "BatchChange", "BatchStageChanged") {
     $last = Invoke-RestMethod "http://172.16.50.177:8001/SizerEventService/api/GetLastEventId?event=$e"
     Start-Sleep -Seconds 6
     Invoke-RestMethod "http://172.16.50.177:8001/SizerEventService/api/GetEvents?event=$e&from=$($last - 1)&to=$last" |
       ConvertTo-Json -Depth 6 | Tee-Object -FilePath "e-$e.json"
     Start-Sleep -Seconds 6
   }
   ```

**Esperado:** en `EventArgs`, `BatchGuid` con un GUID que no esté en ceros, y en `BatchStageChanged` también `Stage`.
Con eso las claves de los eventos de lote coinciden por callback y por recuperación (ADR 0014).

3. Arranca STR otra vez y revisa que cada evento de lote quede una sola vez en el inbox:

   ```powershell
   docker compose exec postgres psql -U str -d str_prueba -c "SELECT event_type, source_sequence, count(*) FROM inbox_messages WHERE source = 'sizer' AND event_type LIKE 'Batch%' GROUP BY 1, 2 HAVING count(*) > 1;"
   ```

   Debe responder sin filas.

**Captura:** `e-BatchChange.json`, `e-BatchStageChanged.json` y la consulta.

## Al terminar

```powershell
Remove-NetFirewallRule -DisplayName "STR prueba bloqueo" -ErrorAction SilentlyContinue
Remove-Item Env:Sizer__ResubscribeMinutes, Env:ConnectionStrings__Str
```

La base `str_prueba` puede quedarse para revisar después, o borrarse con
`docker compose exec postgres dropdb -U str str_prueba`.

Mándame el log (`prueba-str.log`), los JSON y las capturas. Con eso armo la carpeta de resultados en `docs/pruebas/`
y actualizo T2 y el ADR 0014 en `docs/preguntas-abiertas.md`.
