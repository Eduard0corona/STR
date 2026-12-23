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
| E | Un evento de lote trae el mismo `BatchGuid` (y `Stage`) por el callback y por `GetEvents` | Supuesto del ADR 0014 |

Tiempo: una hora, más o menos.

## 0. Preparación

En la laptop, con STR actualizado a `main`:

1. **La IP de la laptop en la red del simulador.** La laptop la toma por DHCP y cambia: el 3 de diciembre era
   172.16.50.182 y el 8, 172.16.50.130. Con una IP equivocada el callback no llega y el paso B parecería una falla de
   STR. Búscala con `ipconfig`: es la «Dirección IPv4» del adaptador conectado a la red del Sizer (172.16.50.x).

   ```powershell
   ipconfig
   $ip = "172.16.50.130"   # pon aquí la que dio ipconfig
   ```

2. **Una base de prueba vacía,** para probar la instalación nueva sin tocar la base de desarrollo:

   ```powershell
   docker compose exec postgres createdb -U str str_prueba
   ```

3. **La configuración de la prueba,** en la misma ventana donde vas a arrancar STR:

   ```powershell
   $env:ConnectionStrings__Str = "Host=localhost;Port=5432;Database=str_prueba;Username=str;Password=str_dev"
   $env:Sizer__BaseUrl = "http://172.16.50.177:8001/"
   $env:Sizer__CallbackUrl = "http://$($ip):5080/integrations/sizer/events/prueba-$(Get-Random)-$(Get-Random)"
   $env:Sizer__SubscribeOnStartup = "true"
   $env:Sizer__ResubscribeMinutes = "2"
   ```

   `ResubscribeMinutes` en 2 es solo para no esperar 10 minutos en cada paso. **Solo con el simulador, nunca con el
   Sizer real.** La base `str_prueba` y estas variables viven solo en esa ventana; no cambian `appsettings.json`.

4. **El simulador del Sizer** corriendo, con un lote y fruta, de modo que se completen packs.

5. Para seguir el log, arranca STR como siempre, guardándolo también en un archivo:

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

2. **Pausa el simulador** para que no se completen packs mientras STR se suscribe. Si siguen saliendo, la primera
   sincronización ya recupera algunos y el cursor avanza antes de que lo veas; STR funciona bien, pero no se puede
   comparar con el punto de partida.
3. Arranca STR (paso 0.5). En «Configuración» de la vista Técnico, la dirección de STR vista desde el Sizer debe
   tener la IP del paso 0.1. En el log, para cada uno de los 4 eventos debe salir, en este orden: `GetLastEventId`,
   `Subscribe` y otra vez `GetLastEventId`, con al menos 5 s entre llamadas. Con el simulador pausado no debe salir
   `GetEvents` en esta primera sincronización; si sale, con «Recuperados …», es que se completó algún pack mientras
   tanto, y también es correcto.
4. Cuando terminen las 4 suscripciones (alrededor de un minuto), revisa el cursor: las 4 filas, con `last_sequence`
   igual al último id que tenía el Sizer. **Anota el de `PackComplete`**: es el punto de partida.
5. En la vista Técnico, la tarjeta del Sizer en amarillo: «Suscrito, pero no ha llegado ningún evento por el
   callback».
6. Reanuda el simulador y espera dos sincronizaciones (unos 4 minutos) con packs completándose.

**Esperado:**
- En el log, `Recuperados N eventos PackComplete del Sizer` en las sincronizaciones después de la primera.
- En «Eventos del Sizer» aparecen esos `PackComplete`.
- La tarjeta dice que los eventos solo llegan por la recuperación.
- La consulta de huecos: `count = max - min + 1`.
- El primer `PackComplete` guardado es el siguiente al punto de partida que anotaste en el paso 4: no entró el
  historial.

**Captura:** las líneas del arranque, la tarjeta, el resultado de las tres consultas.

## B. Abrir el callback con STR corriendo

1. Sin detener STR, quita el bloqueo (como administrador):

   ```powershell
   Remove-NetFirewallRule -DisplayName "STR prueba bloqueo"
   ```

2. En el log empiezan a salir líneas `Callback del Sizer recibido desde <IP>` (ADR 0025). Anota el `Id` del primer `PackComplete` que llega por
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

Antes de detener STR, haz los pasos 1 y 2 de E: necesitan STR corriendo y el callback abierto.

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

## E. Un evento de lote por las dos vías

Se compara el mismo evento de lote tal como llega por el callback y tal como lo devuelve `GetEvents`. Las claves de
los eventos de lote usan `BatchGuid` (y `Stage` en `BatchStageChanged`): si llegan igual por las dos vías, la clave
coincide y no se procesa dos veces (ADR 0014).

1. **Con STR corriendo y el callback abierto** (después de C, antes de D), cambia de lote en el simulador para que
   salgan `BatchChangeStarted`, `BatchChange` y `BatchStageChanged`.
2. En «Eventos del Sizer», abre el `BatchChange` y un `BatchStageChanged` y guarda su cuerpo tal como llegó, con su
   `Id`. Esa es la versión del callback.
3. Sigue con D (STR detenido). En la misma ventana, con 5 s entre llamadas, pide esos mismos eventos por `GetEvents`,
   con los `Id` que anotaste:

   ```powershell
   $ids = @{ "BatchChange" = 0; "BatchStageChanged" = 0 }   # pon aquí los Id del paso 2
   foreach ($e in $ids.Keys) {
     $id = $ids[$e]
     Invoke-RestMethod "http://172.16.50.177:8001/SizerEventService/api/GetEvents?event=$e&from=$id&to=$id" |
       ConvertTo-Json -Depth 6 | Tee-Object -FilePath "e-$e.json"
     Start-Sleep -Seconds 6
   }
   ```

**Esperado:** en cada par, el mismo `BatchGuid` (y no en ceros) y, en `BatchStageChanged`, el mismo `Stage`. Puede
cambiar `EventTime`, que por `GetEvents` viene sin fracción de segundo; por eso no está en la clave. Si la respuesta
viene vacía porque `GetEvents` no incluye sus extremos, repite con `from=$($id - 1)&to=$($id + 1)` y anótalo en T2.

**Captura:** el cuerpo de cada evento según el panel, `e-BatchChange.json` y `e-BatchStageChanged.json`.

## Al terminar

```powershell
Remove-NetFirewallRule -DisplayName "STR prueba bloqueo" -ErrorAction SilentlyContinue
Remove-Item Env:Sizer__ResubscribeMinutes, Env:ConnectionStrings__Str, Env:Sizer__SubscribeOnStartup, `
  Env:Sizer__CallbackUrl, Env:Sizer__BaseUrl -ErrorAction SilentlyContinue
```

O, más simple, cierra esa ventana de PowerShell: las variables viven solo ahí. Si queda abierta con
`Sizer__SubscribeOnStartup` en `true` y alguien vuelve a arrancar STR en ella, se suscribe al Sizer contra la base de
desarrollo.

La base `str_prueba` puede quedarse para revisar después, o borrarse con
`docker compose exec postgres dropdb -U str str_prueba`.

Mándame el log (`prueba-str.log`), los JSON y las capturas. Con eso armo la carpeta de resultados en `docs/pruebas/`
y actualizo T2 y el ADR 0014 en `docs/preguntas-abiertas.md`.
