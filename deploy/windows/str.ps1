<#
Ayuda de STR en el servidor de pruebas de Windows (docs/instalacion-windows-pruebas.md). En PowerShell como
administrador:

  .\str.ps1 clave                          una clave aleatoria de 48 caracteres (callback del Sizer, contraseñas)
  .\str.ps1 config                         pasa C:\STR\config\str.env a la configuración del servicio STR y lo reinicia
  .\str.ps1 admin crear <usuario> ["Nombre visible"]
  .\str.ps1 admin restablecer <usuario>
  .\str.ps1 respaldo                       respalda la base del contenedor str-postgres en C:\STR\respaldos
  .\str.ps1 consola                        corre la API en esta ventana con str.env, para ver por qué no arranca
                                           (detén antes el servicio: Stop-Service STR)

Escrito para Windows PowerShell 5.1, el que trae Windows; también corre en PowerShell 7.
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('clave', 'config', 'admin', 'respaldo', 'consola')]
    [string]$Accion,
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Resto,
    [string]$Raiz = 'C:\STR',
    [string]$Contenedor = 'str-postgres',
    [int]$DiasRespaldo = 30
)

$ErrorActionPreference = 'Stop'
$servicio = 'STR'
# Rutas con Path.Combine y no con Join-Path: así el script también corre fuera de Windows, para probarlo con -Raiz.
$archivoConfig = [System.IO.Path]::Combine($Raiz, 'config', 'str.env')

# str.env no es un script: se lee línea por línea, como lo hace systemd en Linux. La cadena de conexión lleva «;» y
# la contraseña puede llevar «=».
function Read-StrEnv {
    if (-not (Test-Path -LiteralPath $archivoConfig)) { throw "No existe $archivoConfig (guía, sección 6)." }
    $vars = [ordered]@{}
    $numero = 0
    foreach ($linea in Get-Content -LiteralPath $archivoConfig -Encoding UTF8) {
        $numero++
        $texto = $linea.Trim()
        if ($texto -eq '' -or $texto.StartsWith('#') -or $texto.StartsWith(';')) { continue }
        # Como systemd, admite espacios alrededor del nombre y del «=». Una línea que no se puede leer detiene todo: si
        # se saltara, esa variable no llegaría al servicio y STR tomaría la de desarrollo del appsettings.json, que se
        # suscribe al Sizer.
        if ($texto -notmatch '^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*)$') {
            throw "No se puede leer la línea $numero de ${archivoConfig}: $texto"
        }
        # El nombre se guarda antes de quitar las comillas: el -match de abajo sobrescribe $Matches.
        $nombre = $Matches[1]
        $valor = $Matches[2]
        # Como systemd: un valor entre comillas pierde las comillas.
        if ($valor -match '^"(.*)"$' -or $valor -match "^'(.*)'$") { $valor = $Matches[1] }
        $vars[$nombre] = $valor
    }
    # El servicio siempre en producción: en Development STR aplicaría las migraciones y encendería el simulador.
    $vars['ASPNETCORE_ENVIRONMENT'] = 'Production'
    return $vars
}

function New-Clave {
    $bytes = New-Object byte[] 24
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return -join ($bytes | ForEach-Object { $_.ToString('x2') })
}

function Set-ServiceConfig {
    $vars = Read-StrEnv
    $llave = "HKLM:\SYSTEM\CurrentControlSet\Services\$servicio"
    if (-not (Test-Path -LiteralPath $llave)) { throw "No existe el servicio ${servicio}: créalo primero (guía, sección 6)." }
    # Las variables del servicio, solo para STR: Windows se las da al proceso al arrancarlo.
    $lineas = [string[]]@($vars.Keys | ForEach-Object { "$_=$($vars[$_])" })
    New-ItemProperty -LiteralPath $llave -Name Environment -PropertyType MultiString -Value $lineas -Force | Out-Null
    $estado = (Get-Service -Name $servicio).Status
    if ($estado -eq 'Running') {
        Restart-Service -Name $servicio
        Write-Output "Configuración aplicada ($($lineas.Count) variables) y $servicio reiniciado."
    } else {
        Write-Output "Configuración aplicada ($($lineas.Count) variables). $servicio está ${estado}: arráncalo con Start-Service $servicio."
    }
}

# Str.Api.exe con la configuración de str.env, como la recibe el servicio. Corrido a mano sin ella, tomaría la de
# desarrollo del appsettings.json del paquete, que se suscribe al Sizer.
function Invoke-Api([string[]]$Argumentos) {
    $exe = [System.IO.Path]::Combine($Raiz, 'api', 'Str.Api.exe')
    if (-not (Test-Path -LiteralPath $exe)) { throw "No está la API en $exe." }
    $vars = Read-StrEnv
    foreach ($nombre in $vars.Keys) { Set-Item -LiteralPath "Env:$nombre" -Value $vars[$nombre] }
    # Desde la carpeta de la API, como el servicio: ASP.NET Core toma la carpeta actual como raíz, y desde otra no
    # encontraría appsettings.json (sin él, por ejemplo, no hay eventos del Sizer a los que suscribirse).
    Push-Location -LiteralPath ([System.IO.Path]::GetDirectoryName($exe))
    try {
        & $exe @Argumentos
        $codigo = $LASTEXITCODE
    } finally {
        Pop-Location
    }
    exit $codigo
}

function Invoke-Admin {
    if (-not $Resto -or $Resto.Count -lt 2) { throw 'Uso: .\str.ps1 admin crear <usuario> ["Nombre visible"]  |  .\str.ps1 admin restablecer <usuario>' }
    # La contraseña la pide Str.Api sin mostrarla; nunca va como argumento.
    Invoke-Api (@('admin') + $Resto)
}

function Invoke-Docker {
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "Falló: docker $($args -join ' ') (código $LASTEXITCODE). ¿Está corriendo Docker Desktop?" }
}

function Invoke-Respaldo {
    $carpeta = [System.IO.Path]::Combine($Raiz, 'respaldos')
    New-Item -ItemType Directory -Force -Path $carpeta | Out-Null
    $marca = Get-Date -Format 'yyyyMMdd-HHmmss'
    $dentro = "/tmp/str-$marca.dump"
    # Se escribe aparte y se renombra al final, como backup.sh en Linux: un respaldo a medias nunca queda con nombre de
    # respaldo, y la vista Técnico solo cuenta los str-*.dump.
    $parcial = [System.IO.Path]::Combine($carpeta, ".str-$marca.dump.partial")
    $final = [System.IO.Path]::Combine($carpeta, "str-$marca.dump")
    try {
        Invoke-Docker exec $Contenedor pg_dump -U postgres -d str --format=custom "--file=$dentro"
        Invoke-Docker exec $Contenedor pg_restore --list $dentro | Out-Null
        Invoke-Docker cp "${Contenedor}:$dentro" $parcial
        Move-Item -LiteralPath $parcial -Destination $final
    } finally {
        # Limpieza: si falla, no tapa el error de arriba. Sin redirigir su salida de error, que Windows PowerShell 5.1
        # convertiría en excepción.
        $ErrorActionPreference = 'Continue'
        & docker exec $Contenedor rm -f $dentro | Out-Null
        if (Test-Path -LiteralPath $parcial) { Remove-Item -LiteralPath $parcial -Force }
    }
    # Solo borra respaldos de este script más viejos que $DiasRespaldo. Los datos de STR no se tocan.
    $limite = (Get-Date).AddDays(-$DiasRespaldo)
    Get-ChildItem -LiteralPath $carpeta -Filter 'str-*.dump' -File |
        Where-Object { $_.LastWriteTime -lt $limite } |
        Remove-Item -Force
    $kb = [math]::Ceiling((Get-Item -LiteralPath $final).Length / 1KB)
    Write-Output "Respaldo listo: $final ($kb KB)"
}

switch ($Accion) {
    'clave' { Write-Output (New-Clave) }
    'config' { Set-ServiceConfig }
    'admin' { Invoke-Admin }
    'respaldo' { Invoke-Respaldo }
    'consola' { Invoke-Api @() }
}
