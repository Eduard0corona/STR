# Mide el volumen de STR después de días corriendo, por ejemplo con el emulador del Sizer: tamaño de la base,
# mensajes por día y por minuto, cuánto tarda el InboxProcessor y cuánto tardan las consultas del dashboard.
#
# Solo lee: las consultas corren en una sesión de solo lectura y los endpoints que usa leen la base de STR. No llama
# al Sizer (no usa /api/sizer/staged-batches ni /api/sizer/outlets, que sí lo llaman).
#
# Uso, con PowerShell 7, desde la carpeta del repositorio, con STR y PostgreSQL (docker compose) arrancados:
#   ./docs/pruebas/volumen/medir-volumen.ps1
#   ./docs/pruebas/volumen/medir-volumen.ps1 -ConRespaldo     # mide también cuánto tarda y pesa un pg_dump
#   ./docs/pruebas/volumen/medir-volumen.ps1 -StrUsuario soporte -Str https://<ip-de-STR>
#       con una versión de STR que pide sesión: entra con ese usuario (Soporte o Admin) antes de medir y pregunta la
#       contraseña sin mostrarla. -Usuario sigue siendo el rol de PostgreSQL. Con HTTPS configurado, el dashboard ya no
#       responde por el 5080 (redirige a HTTPS): usa la dirección HTTPS, con la autoridad de la planta instalada.
# Deja todo en volumen-AAAAMMDD-HHMM.txt, en la carpeta donde lo corras.
param(
    [string]$Str = "http://localhost:5080",
    [string]$Base = "str",
    [string]$Usuario = "str",
    [string]$StrUsuario,
    [string]$StrContrasena,
    [switch]$ConRespaldo
)

$ErrorActionPreference = "Stop"
# Los acentos de las consultas y del diagnóstico llegan bien a psql y al archivo.
$OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)

$sql = Join-Path $PSScriptRoot "medir-volumen.sql"
$salida = "volumen-$(Get-Date -Format yyyyMMdd-HHmm).txt"

function Psql {
    # -X: sin ~/.psqlrc, para que nada cambie el formato. La entrada llega por stdin.
    param([Parameter(ValueFromPipeline = $true)][string]$Entrada, [string[]]$Opciones = @())
    $Entrada | docker compose exec -T postgres psql -U $Usuario -d $Base -X @Opciones
}

# Con -StrUsuario, la cookie de la sesión va en cada consulta. Sin él, se mide como antes de los usuarios.
$web = @{ UseBasicParsing = $true }
if ($StrUsuario) {
    if (-not $StrContrasena) {
        $segura = Read-Host "Contraseña de $StrUsuario en STR" -AsSecureString
        $StrContrasena = [System.Net.NetworkCredential]::new("", $segura).Password
    }
    $cuerpo = @{ userName = $StrUsuario; password = $StrContrasena } | ConvertTo-Json
    Invoke-RestMethod -Uri "$Str/auth/login" -Method Post -ContentType "application/json" -Body $cuerpo `
        -SessionVariable sesion | Out-Null
    $web.WebSession = $sesion
    # Para medir, no para usar: que no quede en el historial ni en la memoria más de lo necesario.
    $StrContrasena = $null
}

function Medir {
    param([string]$Nombre, [string]$Ruta, [int]$Veces = 5)
    $tiempos = @()
    $bytes = 0
    try {
        foreach ($i in 1..$Veces) {
            $reloj = [Diagnostics.Stopwatch]::StartNew()
            $respuesta = Invoke-WebRequest -Uri "$Str$Ruta" @web
            $reloj.Stop()
            $tiempos += $reloj.Elapsed.TotalMilliseconds
            $bytes = $respuesta.RawContentLength
        }
        $orden = $tiempos | Sort-Object
        "{0,-26} mediana {1,8:N0} ms   máximo {2,8:N0} ms   {3,10:N0} bytes" -f $Nombre, $orden[[int](($Veces - 1) / 2)], $orden[-1], $bytes
    }
    catch {
        $pista = if ($_.Exception.Response.StatusCode -eq 401) { " Esta versión pide sesión: usa -StrUsuario." } else { "" }
        "{0,-26} falló: {1}{2}" -f $Nombre, $_.Exception.Message, $pista
    }
}

& {
    "Volumen de STR, medido $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')"
    "STR: $Str   Base: $Base"
    ""
    Get-Content $sql -Raw | Psql

    ""
    "== Cuánto tardan las consultas del dashboard (5 veces cada una)"
    Medir "overview" "/api/overview"
    Medir "status" "/api/status"
    Medir "diagnostics" "/api/diagnostics"
    Medir "sizer-events" "/api/sizer-events"
    Medir "sizer-events PackComplete" "/api/sizer-events?type=PackComplete"
    $lote = ("SELECT batch_name FROM pack_lots GROUP BY batch_name ORDER BY count(*) DESC LIMIT 1" | Psql -Opciones @("-A", "-t")) -join ""
    if ($lote.Trim()) { Medir "trazabilidad del lote" "/api/trace/lot?code=$([uri]::EscapeDataString($lote.Trim()))" }
    else { "trazabilidad del lote       sin packs: no hay lote que consultar" }
    $bin = ("SELECT bin_code FROM outbound_bins ORDER BY id DESC LIMIT 1" | Psql -Opciones @("-A", "-t")) -join ""
    if ($bin.Trim()) { Medir "trazabilidad del bin" "/api/trace/outbound-bin?code=$([uri]::EscapeDataString($bin.Trim()))" }
    else { "trazabilidad del bin        sin bins de salida" }

    if ($ConRespaldo) {
        ""
        "== Respaldo (pg_dump en formato custom, como deploy/backup.sh, sin guardar el archivo)"
        $bytesRespaldo = $null
        $duracion = Measure-Command {
            $bytesRespaldo = (docker compose exec -T postgres sh -c "pg_dump --format=custom -U $Usuario $Base | wc -c") -join ""
        }
        "{0:N0} bytes en {1:N1} s" -f [long]$bytesRespaldo.Trim(), $duracion.TotalSeconds
    }

    ""
    "== Diagnóstico de STR (el mismo texto que «Copiar diagnóstico»)"
    try { (Invoke-WebRequest -Uri "$Str/api/diagnostics" @web).Content }
    catch { "No se pudo pedir: $($_.Exception.Message)" }
} *>&1 | Tee-Object -FilePath $salida

if ($web.WebSession) {
    try { Invoke-RestMethod -Uri "$Str/auth/logout" -Method Post -Headers @{ "X-STR-Request" = "1" } -WebSession $web.WebSession | Out-Null }
    catch { }
}

""
"Listo: $salida. Revísalo antes de compartirlo; trae códigos de lote y la configuración sin contraseñas."
