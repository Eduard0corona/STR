# Guion: probar el contrato v1 del PLC contra STR

Para que el mecatrónico pruebe el contrato de [plc-contrato-v1.md](../integraciones/plc-contrato-v1.md) contra STR
antes de programar el PLC: la red, el formato de cada request y las respuestas. Con lo que vea puede validar el
contrato o pedir cambios. Los resultados van en una carpeta nueva de `docs/pruebas/`, con la fecha.

Qué se comprueba:

| # | Qué | Por qué |
|---|---|---|
| A | El PLC alcanza a STR y el latido se ve en la vista Técnico | La red de la PC con dos conexiones (M9) y el latido (M10) |
| B | Una lectura de un lote registrado se contesta `valid` en el mismo request | El PLC detiene el bin y le da 5 s a STR (M5) |
| C | Una lectura de un lote no registrado queda en revisión, y la decisión del botón del panel queda en STR | El botón del panel decide (ADR 0023, M14) |
| D | El peso con el id de su lectura queda en su bin | El PLC lo puede agregar (19 de diciembre, M12) |
| E | Un peso que llega antes que su lectura se liga cuando llega | El reenvío del CSV fuera de orden (M4) |
| F | Un reenvío contesta lo mismo y un id reusado se rechaza | El reenvío del CSV con el mismo id (M4); el id no se reinicia (M3) |
| G | Un request mal formado se rechaza y se ve por qué | Lo primero que hace falta al programar el PLC |
| H | Sin latido, el PLC sale en rojo | La frecuencia del latido (M10) |
| I | Con STR detenido no hay respuesta, y el reenvío entra igual | Lo que el PLC guarda en su CSV (M4) |

Tiempo: media hora, más o menos.

**Nunca en el servidor de planta con fruta.** La prueba crea lotes, bins y pesos que quedan en el historial; STR no
borra historial. Va en la PC de pruebas, con una base vacía. Tampoco necesita el Sizer: la configuración de abajo deja
apagadas las dos banderas que escriben en él.

## 0. Preparación

### En la PC de STR

Con STR actualizado a `main`.

1. **La IP de esta PC en la red del PLC.** Con dos conexiones de red, la que sirve es la del adaptador conectado al
   PLC. Búscala con `ipconfig` («Dirección IPv4»).

   ```powershell
   ipconfig
   ```

2. **El dashboard compilado,** desde la carpeta del repositorio. STR lo sirve en el mismo puerto 5080 si se le dice
   dónde está (paso 4); sin eso, `http://localhost:5080` no abre ninguna vista.

   ```powershell
   cd web; npm install; npm run build; cd ..
   ```

3. **Una base de prueba vacía:**

   ```powershell
   docker compose exec postgres createdb -U str str_plc
   ```

4. **La configuración de la prueba,** en la misma ventana donde vas a arrancar STR, desde la carpeta del repositorio.
   Vive solo en esa ventana; no cambia `appsettings.json`.

   ```powershell
   $env:ConnectionStrings__Str = "Host=localhost;Port=5432;Database=str_plc;Username=str;Password=str_dev"
   $env:Urls = "http://0.0.0.0:5080"
   $env:Web__Root = (Resolve-Path "web\dist").Path
   $env:Sizer__SubscribeOnStartup = "false"
   $env:Traceability__ActivateBatchesInSizer = "false"
   ```

5. **El firewall de Windows** deja entrar al puerto 5080 solo desde la máquina que hace de PLC. Con su IP en la red
   del PLC (`ipconfig` en esa máquina), en una ventana de PowerShell como administrador:

   ```powershell
   New-NetFirewallRule -DisplayName "STR prueba PLC" -Direction Inbound -Protocol TCP -LocalPort 5080 `
     -RemoteAddress IP-DEL-PLC -Action Allow
   ```

   Sin `-RemoteAddress`, cualquier equipo de la otra red de la PC llegaría a STR sin contraseña, incluido el
   simulador, que existe en desarrollo. Si la máquina que hace de PLC es esta misma PC, sáltate este paso y usa
   `http://localhost:5080` como `$str`: el firewall no filtra `localhost`.

6. **Arranca STR**, guardando el log también en un archivo:

   ```powershell
   dotnet run --project src/Str.Api *>&1 | Tee-Object -FilePath prueba-plc.log
   ```

   En desarrollo STR crea las tablas en `str_plc` al arrancar. Abre el dashboard en `http://localhost:5080` y deja a la
   vista la vista Técnico.

7. **Registra el lote de prueba,** desde otra ventana:

   ```powershell
   Invoke-RestMethod -Method Post "http://localhost:5080/api/lots" -ContentType "application/json" -Body '{"code":"L-PRUEBA-1"}'
   ```

   Responde con `ok` en `True`, aunque el lote ya estuviera registrado.

### En la máquina que hace de PLC

Puede ser la laptop del mecatrónico, conectada a la red del PLC, o la misma PC de STR si todavía no hay otra. Desde
otra máquina se prueba también la red.

En PowerShell, con la IP del paso 1:

```powershell
$str = "http://IP-DE-STR:5080"            # la IP de la PC de STR en la red del PLC
$estacion = "recepcion-1"
$corrida = Get-Date -Format "HHmmss"     # los requestId de cada corrida no chocan con los de otra

# La hora del PLC con su zona, como pide el contrato.
function Hora { (Get-Date).ToString("yyyy-MM-ddTHH:mm:sszzz") }

# El cuerpo de la respuesta en una línea; si no es JSON, tal cual.
function Cuerpo($texto) { try { $texto | ConvertFrom-Json | ConvertTo-Json -Compress -Depth 5 } catch { $texto } }

# Manda un request y muestra el código y el cuerpo de la respuesta, también si es un error.
function Plc($metodo, $ruta, $cuerpo) {
  $params = @{ Method = $metodo; Uri = "$str$ruta"; UseBasicParsing = $true }
  if ($cuerpo) {
    $json = $cuerpo | ConvertTo-Json -Compress
    "> $json"
    $params.ContentType = "application/json; charset=utf-8"
    $params.Body = [System.Text.Encoding]::UTF8.GetBytes($json)
  }
  try { $r = Invoke-WebRequest @params; "< $([int]$r.StatusCode) $(Cuerpo $r.Content)" }
  catch {
    if ($_.Exception.Response) { "< $([int]$_.Exception.Response.StatusCode) $(Cuerpo $_.ErrorDetails.Message)" }
    else { "< sin respuesta: $($_.Exception.Message)" }
  }
}
```

`Plc` imprime lo que manda (`>`) y lo que recibe (`<`). Los mismos JSON sirven en cualquier herramienta, como Postman o
el propio PLC. Según la herramienta, los acentos de las respuestas pueden verse escapados (`\u00f3` en lugar de `ó`): es
el mismo texto en JSON.

## A. El PLC alcanza a STR: latido

```powershell
Test-NetConnection -ComputerName "IP-DE-STR" -Port 5080   # TcpTestSucceeded : True
Plc Post "/integrations/plc/v1/heartbeat" ([ordered]@{ station = $estacion; sentAt = (Hora) })
```

**Esperado:** `< 200 {"serverTime":"…"}`. En la vista Técnico, la tarjeta del PLC dice «Con comunicación: último latido
hace … s» y, abajo, «Último latido: recepcion-1 …».

Si `Test-NetConnection` da `False`, el problema es la red o el firewall (paso 5), no STR.

## B. Lectura de un lote registrado

```powershell
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{
  requestId = "R-$corrida-1"; station = $estacion; lotCode = "L-PRUEBA-1"; occurredAt = (Hora) })
```

**Esperado:** `< 200 {"requestId":"R-…-1","decision":"valid","lotCode":"L-PRUEBA-1","reason":null}`, en menos de un
segundo. Con `valid` el PLC suelta el bin.

## C. Lectura en revisión y la decisión del botón

Con la ADR 0023 (19 de diciembre), el operador decide un bin en revisión con el botón del panel de Rochin, y el PLC le
manda la decisión a STR ([contrato](../integraciones/plc-contrato-v1.md), sección 2). El PLC no consulta el estado para
esperar al operador: la consulta solo hace falta tras un `202`. Necesita una versión de STR con
`POST /reception/decisions`.

```powershell
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{
  requestId = "R-$corrida-2"; station = $estacion; lotCode = "L-NO-EXISTE"; occurredAt = (Hora) })
```

**Esperado:** `"decision":"review"` con `"reason":"Lote no registrado"`. El PLC deja el bin detenido, y en la vista
Operación aparece en «Por atender», sin botones.

Ahora, como si el operador presionara continuar en el panel, con la estación de la lectura. Con un lote no registrado
no debería presionarlo, pero la prueba muestra qué hace STR si lo hace:

```powershell
Plc Post "/integrations/plc/v1/reception/decisions" ([ordered]@{
  requestId = "D-$corrida-2"; station = $estacion; readRequestId = "R-$corrida-2"; decision = "released"
  occurredAt = (Hora) })
Plc Get "/integrations/plc/v1/reception/reads/$estacion/R-$corrida-2"
```

**Esperado:** la decisión contesta `"accepted":true` y el bin sale de «Por atender». La consulta dice
`"status":"rejected"` con la hora en `decidedAt`: STR no crea el lote `L-NO-EXISTE`, registra el bin como rechazado y
avisa en el dashboard que hay que sacarlo de la línea (ADR 0023). Un bin en revisión de un lote registrado, por ejemplo
uno cerrado, sí queda `"released"` y ligado a su lote. Con `"decision":"rejected"` queda `"rejected"`.

## D. Peso de un bin con el id de su lectura

```powershell
Plc Post "/integrations/plc/v1/reception/weights" ([ordered]@{
  requestId = "W-$corrida-1"; station = $estacion; readRequestId = "R-$corrida-1"; netWeightKg = 381.2; occurredAt = (Hora) })
```

**Esperado:** `< 200 {"requestId":"W-…-1","accepted":true,"duplicate":false}`. En la vista Trazabilidad, el lote
`L-PRUEBA-1` muestra un bin de `recepcion-1` con 381.2 kg: el de la lectura del paso B. La vista no muestra el
`requestId`; el bin se reconoce por su hora.

## E. Peso que llega antes que su lectura

```powershell
Plc Post "/integrations/plc/v1/reception/weights" ([ordered]@{
  requestId = "W-$corrida-3"; station = $estacion; readRequestId = "R-$corrida-3"; netWeightKg = 402.7; occurredAt = (Hora) })
```

**Esperado:** `200`. En la vista Técnico, «Pesos sin lectura» muestra 402.7 kg con «Su lectura todavía no llega».

```powershell
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{
  requestId = "R-$corrida-3"; station = $estacion; lotCode = "L-PRUEBA-1"; occurredAt = (Hora) })
```

**Esperado:** `valid`, y el peso sale de «Pesos sin lectura»: quedó en su bin.

## F. Reenvío e id reusado

El mismo request otra vez, como lo reenviaría el PLC desde su CSV:

```powershell
$lectura = [ordered]@{ requestId = "R-$corrida-4"; station = $estacion; lotCode = "L-PRUEBA-1"; occurredAt = (Hora) }
Plc Post "/integrations/plc/v1/reception/reads" $lectura
$lectura.resent = $true
Plc Post "/integrations/plc/v1/reception/reads" $lectura
```

**Esperado:** las dos contestan lo mismo (`valid`), y en la vista Trazabilidad el lote `L-PRUEBA-1` suma un solo bin
por esa lectura, no dos.

El mismo `requestId` con otro contenido, como pasaría si el PLC reiniciara su numeración:

```powershell
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{
  requestId = "R-$corrida-4"; station = $estacion; lotCode = "L-OTRO"; occurredAt = (Hora) })
```

**Esperado:** `< 409 {"error":"El requestId ya se usó con otro contenido: STR no procesó nada."}`. Aparece en «Requests
del PLC rechazados», en la vista Técnico.

## G. Requests mal formados

```powershell
# Sin occurredAt
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{ requestId = "R-$corrida-5"; station = $estacion; lotCode = "L-PRUEBA-1" })
# Hora sin zona
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{
  requestId = "R-$corrida-6"; station = $estacion; lotCode = "L-PRUEBA-1"; occurredAt = (Get-Date).ToString("yyyy-MM-ddTHH:mm:ss") })
# Estación con acento
Plc Post "/integrations/plc/v1/reception/reads" ([ordered]@{
  requestId = "R-$corrida-7"; station = "recepción 1"; lotCode = "L-PRUEBA-1"; occurredAt = (Hora) })
```

**Esperado:** los tres contestan `400` con el motivo: «Falta occurredAt.», un error de JSON que dice que la hora va con
zona, y «station lleva de 1 a 64 caracteres…». Los tres aparecen en «Requests del PLC rechazados»; el de la hora sin
zona, sin estación ni id, porque STR no pudo leer ese JSON. Ninguno crea un bin.

## H. Sin latido

Deja de mandar latidos más de 30 segundos (`Plc:HeartbeatTimeoutSeconds`).

**Esperado:** en la vista Técnico, el PLC sale en rojo: «No llega el latido del PLC (recepcion-1) desde hace … s».
Al mandar otro latido (paso A), vuelve a «Con comunicación».

Una estación que no va a volver a mandar latido, como una de prueba, se quita con «Quitar», junto a su último latido en
la tarjeta del PLC. **Esperado:** pide confirmar en la misma fila; al confirmar, la estación desaparece y el PLC deja de
estar en rojo por ella. Si vuelve a mandar latido, aparece otra vez.

El PLC real mandaría el latido solo; para ver cómo se ve, este ciclo manda uno cada 10 s hasta que lo detengas con
Ctrl+C:

```powershell
while ($true) { Plc Post "/integrations/plc/v1/heartbeat" ([ordered]@{ station = $estacion; sentAt = (Hora) }); Start-Sleep -Seconds 10 }
```

## I. STR detenido

Antes de detenerlo, copia el diagnóstico («Copiar diagnóstico», en la vista Técnico) y guárdalo: el último latido de
cada estación vive en memoria y se pierde al detener STR. Los rechazos de los pasos F y G quedan en la base y se ven
también después de arrancar otra vez.

Detén STR (Ctrl+C en su ventana) y manda una lectura:

```powershell
$csv = [ordered]@{ requestId = "R-$corrida-8"; station = $estacion; lotCode = "L-PRUEBA-1"; occurredAt = (Hora) }
Plc Post "/integrations/plc/v1/reception/reads" $csv
```

**Esperado:** `< sin respuesta: …`. Es cuando el PLC guarda el request en su CSV.

Arranca STR otra vez en la misma ventana, ahora con `-Append` para no borrar el log de los pasos anteriores:

```powershell
dotnet run --project src/Str.Api *>&1 | Tee-Object -FilePath prueba-plc.log -Append
```

Reenvía el mismo request, como lo haría el PLC desde su CSV:

```powershell
$csv.resent = $true
Plc Post "/integrations/plc/v1/reception/reads" $csv
```

**Esperado:** `200` con `valid`. La hora del bin es la de `occurredAt`, no la del reenvío. En la vista Técnico, «Cuándo
no estuvo corriendo STR» muestra el hueco.

## Resultados

Anota lo que pasó en cada paso. Junta los dos diagnósticos, el que copiaste antes del paso I y otro al terminar, y el
archivo `prueba-plc.log`.

| # | Resultado | Notas |
|---|---|---|
| A | | |
| B | | |
| C | | |
| D | | |
| E | | |
| F | | |
| G | | |
| H | | |
| I | | |

Lo que el mecatrónico decida al verlo va a [preguntas-abiertas.md](../preguntas-abiertas.md), textual y con fecha:
qué espera cuando el lote no es válido (M5), qué manda con la decisión del botón (M14) y lo que siga abierto de
M12 a M17.

Antes de cerrar, confirma con él dos cosas de las que depende cómo registra STR lo que llega del CSV (ADR 0023):
- que una lectura sin respuesta de STR (`503`, error de red o STR caído) solo va al CSV si el operador acepta el bin,
  y que un bin rechazado no se guarda (su respuesta a M5);
- que el reenvío desde el CSV lleve `"resent": true` (contrato, sección 1).

## Al terminar

En la PC de STR:

```powershell
Remove-NetFirewallRule -DisplayName "STR prueba PLC" -ErrorAction SilentlyContinue   # como administrador
Remove-Item Env:ConnectionStrings__Str, Env:Urls, Env:Web__Root, Env:Sizer__SubscribeOnStartup, `
  Env:Traceability__ActivateBatchesInSizer -ErrorAction SilentlyContinue
```

O cierra esa ventana de PowerShell: las variables viven solo ahí. La base `str_plc` puede quedarse para repetir la
prueba; para borrarla, `docker compose exec postgres dropdb -U str str_plc`.
