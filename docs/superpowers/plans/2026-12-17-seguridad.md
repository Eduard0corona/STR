# Seguridad (versión local): plan de implementación

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Que solo personas y equipos autorizados usen STR, por HTTPS, con roles, PIN en la línea, claves de equipos y bitácora.

**Architecture:** ASP.NET Core Identity con cookie de mismo origen, tablas en `StrDbContext` (una sola cadena de migraciones).
Políticas de autorización por grupo de endpoints, cuentas de dispositivo para la estación de línea y la pantalla fija, y
claves de equipo verificadas en `/integrations/*`. Kestrel sirve HTTPS (443) para personas y HTTP (5080) solo para
integraciones, con un certificado de una autoridad propia que crea un script de despliegue.

**Tech Stack:** .NET 10 (minimal API, Identity, EF Core 10, Npgsql), PostgreSQL, React 19 + TypeScript + Vite, SignalR,
xUnit + Testcontainers, bash + openssl para el despliegue.

**Spec:** `docs/superpowers/specs/2026-12-17-seguridad-design.md` (aprobado el 17 de diciembre de 2026).

## Cómo se entrega

Cuatro fases, cada una en su rama desde `main` y su PR; cada una deja STR funcionando y desplegable. El orden importa:

| Fase | Rama | Deja |
|---|---|---|
| 1. HTTPS | `ccr-ce55d452-https` | HTTPS en 443 con autoridad propia; HTTP 5080 sigue igual que hoy. |
| 2. Usuarios y bitácora | `ccr-ce55d452-usuarios` | Inicio de sesión, roles, administración de usuarios, bitácora. |
| 3. Estación, PIN y pantalla fija | `ccr-ce55d452-estaciones` | Liberar con PIN en la línea, pantalla fija, Registrar lote en Operación. |
| 4. Equipos y Simulador | `ccr-ce55d452-equipos` | Claves del PLC y del Sizer, 5080 solo para integraciones, Simulador por HTTPS. |

Al final de cada fase: compilar Release y Debug con `-warnaserror`, `dotnet test Str.slnx`, `cd web && npm run build`,
`shellcheck` de los scripts que cambien, abrir el PR en borrador y pasarlo por la revisión automática.

La Fase 2 no se despliega en planta sin la Fase 1: la cookie es `Secure` y sin HTTPS nadie podría iniciar sesión.

## Global Constraints

- Código e identificadores en inglés; comentarios, documentación, textos de interfaz y mensajes de error en español.
- Las reglas de `CLAUDE.md` siguen: inbox con clave única, una transacción por evento (la entrada de bitácora de una
  liberación va en la misma transacción que la liberación), avisos de SignalR después del commit, integraciones detrás de
  puertos, nada fijo de la planta en el código.
- No encender `Sizer:SubscribeOnStartup` ni `Traceability:ActivateBatchesInSizer` en la configuración del repositorio.
  No tocar `src/Str.Api/appsettings.json` salvo lo que diga una tarea (trae cambios del usuario).
- Contraseña: mínimo 12 caracteres, sin reglas de composición, rechazando las comunes. Bloqueo: 5 intentos, 15 minutos.
- PIN: exactamente 6 dígitos, con hash. Bloqueo por usuario: 5 fallos seguidos, 15 minutos. Nunca se bloquea la estación.
  Alerta de estación: 10 PIN fallidos en 10 minutos.
- Sesión de persona: 30 minutos sin uso (los refrescos automáticos no cuentan) y 12 horas como máximo. Sesión de
  dispositivo: 30 días, se renueva con el uso, revocable.
- Cookie `HttpOnly`, `SameSite=Strict`, `Secure`, nombre `__Host-str` cuando `Auth:RequireHttps` es `true` (por omisión).
- Certificado del servidor: 730 días. Tarjeta «Certificado»: amarillo a 30 días de vencer, rojo vencido o ilegible.
- Usuarios y dispositivos se desactivan o revocan, nunca se borran. La bitácora solo admite inserciones.
- Roles (valores exactos): `Operador`, `Supervisor`, `Calidad`, `Duenos`, `Soporte`, `Admin`. Tipos de dispositivo:
  `LineStation`, `FixedScreen`.
- Puertos: HTTPS `443` para personas; HTTP `5080` solo `/integrations/*` y `/health`.
- Cada request rechazado por credencial responde `401` y queda en `rejected_requests` y en la bitácora.

## Review Focus

1. **Bin en revisión con el PIN del operador bloqueado:** el supervisor libera con su PIN desde la misma estación sin
   esperar. Prueba en la Tarea 13.
2. **Sesión abierta en la pestaña Técnico que solo refresca:** se cierra a los 30 minutos aunque `useStatus` pida cada
   15 s. Prueba en la Tarea 5.
3. **Cookie robada de una estación revocada:** deja de servir en menos de 60 s. Prueba en la Tarea 12.
4. **Clave del PLC de la estación A usada con `station` B:** `401`, sin crear el bin. Prueba en la Tarea 17.
5. **Request del Sizer con la clave en la ruta:** la clave no aparece en el log, el diagnóstico ni la vista Técnico.
   Prueba en la Tarea 18.

---

## Fase 1: HTTPS con autoridad propia

### Task 1: Encabezados de seguridad en HTTPS

**Files:**
- Create: `src/Str.Api/Security/SecurityHeaders.cs`
- Modify: `src/Str.Api/Program.cs`
- Test: `tests/Str.Tests/SecurityHeadersTests.cs`

**Interfaces:**
- Produces: `public static class SecurityHeaders { public static void Use(WebApplication app); }`

- [ ] **Step 1: Write the failing tests** (TestServer con un endpoint `GET /x` y `SecurityHeaders.Use` antes del mapeo)

```csharp
[Fact] public async Task Https_responses_carry_the_security_headers()
// request a https://localhost/x
// Assert: Strict-Transport-Security == "max-age=31536000"; X-Frame-Options == "DENY";
// X-Content-Type-Options == "nosniff"; Referrer-Policy == "no-referrer";
// Content-Security-Policy == "default-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self'; frame-ancestors 'none'"
[Fact] public async Task Http_responses_do_not_carry_hsts()
// request a http://localhost/x → sin Strict-Transport-Security; sí X-Frame-Options
```

- [ ] **Step 2: Run** `dotnet test --filter SecurityHeadersTests` → FAIL (no existe `SecurityHeaders`).
- [ ] **Step 3: Implement** `SecurityHeaders.Use`: middleware que agrega los encabezados con `Response.OnStarting`; HSTS
  solo si `Request.IsHttps`. En `Program.cs`, después de `builder.Build()` y antes de `DashboardFiles.Use`. Si el
  dashboard compilado usa estilos en línea, el constructor revisa `web/dist` y ajusta `style-src` lo mínimo, anotándolo.
- [ ] **Step 4: Run** `dotnet test --filter SecurityHeadersTests` → PASS; `npm run build` y abrir el dashboard sin
  errores de CSP en la consola (Playwright, `deviceScaleFactor: 1`).
- [ ] **Step 5: Commit** `git commit -m "HTTPS: encabezados de seguridad"`.

### Task 2: Tarjeta «Certificado» en la salud

**Files:**
- Create: `src/Str.Api/Status/CertificateStatus.cs`
- Modify: `src/Str.Api/Status/HealthRules.cs`, `src/Str.Api/Status/SystemStatus.cs`, `src/Str.Api/Program.cs`
- Test: `tests/Str.Tests/CertificateStatusTests.cs`

**Interfaces:**
- Produces: `public sealed record CertificateSnapshot(string Path, DateTimeOffset? NotAfter, string? Subject, string? Error);`
  `public sealed class CertificateMonitor(string? certificatePath) { public CertificateSnapshot? Check(); }` (null si no hay
  ruta); `HealthRules.Certificate(CertificateSnapshot? c, DateTimeOffset now) → ComponentHealth` con `Key = "certificate"`,
  `Name = "Certificado"`. La ruta sale de `Kestrel:Endpoints:Https:Certificate:Path`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void Without_https_configured_it_is_off()          // null → HealthState.Off, "No se usa HTTPS."
[Fact] public void Far_from_expiry_it_is_ok()                    // NotAfter = now + 200 d → Ok, mensaje con la fecha
[Fact] public void Thirty_days_or_less_is_a_warning()           // now + 30 d → Warn, contiene "vence en 30 días"
[Fact] public void Expired_is_red()                              // now - 1 d → Bad, contiene "venció"
[Fact] public void An_unreadable_file_is_red_with_the_reason()   // Error != null → Bad
[Fact] public void The_monitor_reads_a_real_pem()                // genera un cert con CertificateRequest, lo escribe en PEM, Check() da su NotAfter
```

- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement** `CertificateMonitor.Check` con `X509Certificate2.CreateFromPemFile(path)`; atrapa
  `IOException`/`CryptographicException`. `SystemStatus` agrega el componente fuera del `try` de la base, como el respaldo.
- [ ] **Step 4: Run** → PASS, y `StatusTests`/`SystemStatusTests` siguen pasando (ajustar constructores, no aserciones).
- [ ] **Step 5: Commit** `git commit -m "HTTPS: la vista Técnico avisa antes de que venza el certificado"`.

### Task 3: Autoridad propia, Kestrel con dos puertos y despliegue

**Files:**
- Create: `deploy/certificados.sh`, `docs/decisiones/0021-https-con-autoridad-propia.md`
- Modify: `deploy/publish.sh`, `deploy/update.sh` (lista de archivos del paquete), `deploy/str.env.example`,
  `deploy/systemd/str-api.service`, `docs/despliegue.md` (tabla, secciones 2, 3, 4 y 5), `CLAUDE.md`

**Interfaces:**
- Produces: `deploy/certificados.sh autoridad` (crea `/etc/str/ca/ca.key` 600 root y `ca.crt`, 10 años, RSA 4096) y
  `deploy/certificados.sh servidor <ip> [nombre]` (emite `/etc/str/tls/str.crt` y `str.key`, 730 días, SAN con la IP y el
  nombre, `root:str` 640; avisa si `ca.key` sigue en el servidor y cómo sacarla). Configuración en `str.env`:
  `Kestrel__Endpoints__Https__Url=https://0.0.0.0:443`, `Kestrel__Endpoints__Https__Certificate__Path=/etc/str/tls/str.crt`,
  `Kestrel__Endpoints__Https__Certificate__KeyPath=/etc/str/tls/str.key`, `Kestrel__Endpoints__Http__Url=http://0.0.0.0:5080`;
  se quita `Urls`.

- [ ] **Step 1:** Escribir `certificados.sh` (`set -Eeuo pipefail`, mensajes en español, se niega a sobrescribir una
  autoridad existente sin `--reemplazar`). `shellcheck deploy/certificados.sh` sin avisos.
- [ ] **Step 2:** En el contenedor de systemd de las pruebas de `update.sh` (Ubuntu 24.04): crear la autoridad, emitir
  para la IP del contenedor, arrancar STR con la configuración nueva y comprobar con
  `curl --cacert /etc/str/ca/ca.crt https://<ip>/health` → `{"status":"ok"}`, y que `http://<ip>:5080/health` sigue.
  La tarjeta «Certificado» sale en verde con la fecha.
- [ ] **Step 3:** `str-api.service`: `AmbientCapabilities=CAP_NET_BIND_SERVICE` y
  `CapabilityBoundingSet=CAP_NET_BIND_SERVICE`. `publish.sh` copia `certificados.sh`. `update.sh` lo exige en el paquete.
- [ ] **Step 4:** Documentar: instalar `ca.crt` en Windows (raíz de confianza), Android e iPad; reemitir si cambia la
  IP; sacar `ca.key` del servidor; ADR 0021 (autoridad propia vs autofirmado vs público, como en el diseño).
- [ ] **Step 5: Commit** `git commit -m "HTTPS: autoridad propia, puerto 443 y despliegue"`.

---

## Fase 2: Usuarios, sesiones, roles y bitácora

### Task 4: Modelo de Identity y bitácora en la base

**Files:**
- Create: `src/Str.Infrastructure/Identity/StrUser.cs`, `src/Str.Infrastructure/Audit/AuditEntry.cs`,
  `src/Str.Infrastructure/Audit/AuditLog.cs`, migración `AddIdentityAndAudit`
- Modify: `Directory.Packages.props` (`Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.0),
  `src/Str.Infrastructure/Str.Infrastructure.csproj`, `src/Str.Infrastructure/Persistence/StrDbContext.cs`,
  `tests/Str.Tests/PostgresFixture.cs` (`TRUNCATE` con las tablas nuevas)
- Test: `tests/Str.Tests/AuditLogTests.cs`, `tests/Str.Tests/MigrationTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class StrUser : IdentityUser<long> { string DisplayName; bool IsActive = true; bool MustChangePassword; string? PinHash; int PinFailedCount; DateTimeOffset? PinLockoutEnd; }`
  - `StrDbContext : IdentityDbContext<StrUser, IdentityRole<long>, long>`, tablas `users`, `roles`, `user_roles`,
    `user_claims`, `user_logins`, `user_tokens`, `role_claims`.
  - `public sealed class AuditEntry { long Id; DateTimeOffset At; string? UserName; string? Device; string Action; string? Target; string Result; string? Ip; string? Detail; }`
    en `audit_log` (`Action` 100, `Target` 200, `Result` 20, `Detail` 500; índices `(At)`, `(UserName, At)`, `(Action, At)`).
  - `public sealed record AuditEvent(string Action, string Result, string? UserName = null, string? Device = null, string? Target = null, string? Ip = null, string? Detail = null);`
  - `public sealed class AuditLog(StrDbContext db, TimeProvider time) { void Add(AuditEvent e); Task RecordNowAsync(AuditEvent e, CancellationToken ct); }`
    `Add` solo agrega al contexto (lo guarda quien hace `SaveChanges`, en la misma transacción); `RecordNowAsync` guarda
    con su propio contexto.
  - Acciones (constantes en `AuditActions`): `login`, `logout`, `login-failed`, `locked`, `password-changed`,
    `bin-released`, `bin-rejected`, `lot-registered`, `user-created`, `user-roles-changed`, `user-password-reset`,
    `user-deactivated`, `user-activated`, `pin-set`, `pin-failed`, `pin-locked`, `device-created`, `device-registered`,
    `device-revoked`, `key-created`, `key-revoked`, `equipment-rejected`, `simulator-step`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Add_is_saved_with_the_caller_transaction()   // Add + SaveChanges → 1 fila; Add sin SaveChanges → 0
[Fact] public async Task RecordNow_is_saved_on_its_own()               // RecordNowAsync → 1 fila con At = time.GetUtcNow()
[Fact] public async Task The_log_cannot_be_updated_or_deleted()         // UPDATE/DELETE por SQL → PostgresException "audit_log solo admite inserciones"
[Fact] public async Task Identity_tables_exist_after_migrating()        // MigrationTests: users, roles, user_roles existen
```

- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement** entidades, configuración (snake_case como el resto), migración con un trigger
  `BEFORE UPDATE OR DELETE ON audit_log` que lanza la excepción, y
  `dotnet ef migrations add AddIdentityAndAudit --project src/Str.Infrastructure --output-dir Persistence/Migrations`.
- [ ] **Step 4: Run** `dotnet test` completo → PASS.
- [ ] **Step 5: Commit** `git commit -m "Usuarios: tablas de Identity y bitácora"`.

### Task 5: Autenticación por cookie, políticas y sesiones

**Files:**
- Create: `src/Str.Api/Security/Roles.cs`, `src/Str.Api/Security/Policies.cs`, `src/Str.Api/Security/AuthSetup.cs`,
  `src/Str.Api/Security/SessionRules.cs`, `src/Str.Api/Security/CommonPasswordValidator.cs`,
  `src/Str.Api/Security/common-passwords.txt` (recurso embebido: `Passwords/Common-Credentials/10k-most-common.txt` de
  SecLists, licencia MIT, citada en el comentario; si la red no deja descargarla, detenerse y avisar)
- Modify: `src/Str.Api/Program.cs`
- Test: `tests/Str.Tests/SessionRulesTests.cs`, `tests/Str.Tests/PasswordRulesTests.cs`

**Interfaces:**
- Produces:
  - `Roles.Operador|Supervisor|Calidad|Duenos|Soporte|Admin` (strings exactos de Global Constraints).
  - `Policies.ViewOperation|ReviewBins|RegisterLots|Trace|Health|Technical|Simulator|Administer|Audit`, con los roles de
    la tabla de permisos del diseño (los dispositivos se agregan en la Fase 3).
  - `public static class AuthSetup { void AddStrAuth(this IServiceCollection s, IConfiguration c); void UseStrAuth(this WebApplication app); }`
  - `public static class SessionRules { const string LastActivityClaim = "str:last"; const string IssuedClaim = "str:issued"; const string BackgroundHeader = "X-STR-Background";
    static SessionDecision Evaluate(DateTimeOffset issued, DateTimeOffset lastActivity, DateTimeOffset now, bool background, bool device); }`
    con `enum SessionDecision { Keep, Touch, Expire }`.
  - Política de respaldo: todo pide sesión salvo `/health`, `/health/ready`, `/integrations/*`, `/auth/login` y los
    archivos del dashboard.
  - Las peticiones que cambian algo en `/api` y `/auth` (salvo `/auth/login`) exigen el header `X-STR-Request: 1` (contra
    CSRF, además de `SameSite=Strict`); sin él, `400`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public void A_person_idle_for_30_minutes_expires()            // last = now-30min → Expire
[Fact] public void Background_requests_do_not_touch_the_session()    // last = now-29min, background=true → Keep (no Touch)
[Fact] public void A_person_action_touches_the_session()             // last = now-10min, background=false → Touch
[Fact] public void Twelve_hours_is_the_limit_even_with_activity()    // issued = now-12h, last = now → Expire
[Fact] public void A_device_session_does_not_expire_for_idleness()   // device, last = now-2h → Keep; issued = now-30d → Expire
[Fact] public async Task Eleven_characters_is_too_short()            // PasswordRulesTests con UserManager real
[Fact] public async Task A_common_password_is_rejected()             // "contraseña123" o una de la lista → error en español
[Fact] public async Task Five_wrong_passwords_lock_for_15_minutes()
```

- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement** `AddIdentityCore<StrUser>().AddRoles<IdentityRole<long>>().AddEntityFrameworkStores<StrDbContext>().AddSignInManager()`;
  cookie con las opciones de Global Constraints; `OnValidatePrincipal` aplica `SessionRules.Evaluate` (Touch reescribe
  la cookie con `str:last` nuevo; Expire rechaza y cierra); `OnRedirectToLogin`/`OnRedirectToAccessDenied` devuelven
  `401`/`403` sin redirigir. `Auth:RequireHttps` en `false` solo en `Development` (vía `launchSettings.json`).
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `git commit -m "Usuarios: cookie de sesión, políticas y reglas de contraseña"`.

### Task 6: Endpoints de sesión y salud local

**Files:**
- Create: `src/Str.Api/Security/AuthEndpoints.cs`, `tests/Str.Tests/DashboardEndpointsHost.cs`
- Modify: `src/Str.Api/Endpoints.cs` (`/health/ready`)
- Test: `tests/Str.Tests/AuthEndpointsTests.cs`, `tests/Str.Tests/HealthReadyTests.cs`

**Interfaces:**
- Produces:
  - `POST /auth/login {userName, password}` → `200 Me` | `401 {error}` | `423 {error, until}`; `POST /auth/logout` → `204`;
    `GET /auth/me` → `Me`; `POST /auth/password {current, new}` → `204` | `400 {errors[]}`.
  - `public sealed record Me(string UserName, string DisplayName, string[] Roles, bool MustChangePassword, DeviceInfo? Device, bool SimulatorEnabled);`
    (`DeviceInfo` y `SimulatorEnabled` en `null`/`false` hasta las fases 3 y 4).
  - Con `MustChangePassword`, todo salvo `/auth/*` responde `403 {error:"Cambia tu contraseña temporal."}`.
  - `GET /health/ready` → solo desde loopback (`RemoteIpAddress` es loopback; si no, `404`):
    `{database:"ok"|"error", version:"<commit>"}`.
  - Límite por IP (`AddRateLimiter`, política `"login"`): 10 intentos de `/auth/login` por minuto por IP; el siguiente
    `429 {error:"Demasiados intentos. Espera un minuto."}`. Se suma al bloqueo por usuario de Identity.
  - `DashboardEndpointsHost.StartAsync(PostgresFixture pg, ...)`: como `IntegrationEndpointsHost`, con `AddStrAuth` y los
    endpoints del dashboard, y `Task<HttpClient> SignedInAs(string userName, params string[] roles)` que crea el usuario y
    devuelve un cliente con la cookie.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Login_ok_sets_the_cookie_and_audits()          // 200, Set-Cookie __Host-str, bitácora "login" ok
[Fact] public async Task Wrong_password_is_401_and_audited()            // 401, bitácora "login-failed"
[Fact] public async Task A_deactivated_user_cannot_log_in()             // IsActive=false → 401 con el mismo mensaje
[Fact] public async Task Locked_user_gets_423_with_until()
[Fact] public async Task Temporary_password_blocks_everything_but_auth() // MustChangePassword → GET /api/overview 403; POST /auth/password 204; luego 200
[Fact] public async Task Health_ready_answers_only_on_loopback()        // RemoteIp 127.0.0.1 → 200 {database:"ok"}; 10.0.0.5 → 404
[Fact] public async Task The_eleventh_login_in_a_minute_from_one_ip_is_429()
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS.
- [ ] **Step 5: Commit** `git commit -m "Usuarios: inicio de sesión, cambio de contraseña y salud local"`.

### Task 7: Proteger el dashboard, SignalR y la liberación

**Files:**
- Modify: `src/Str.Api/Endpoints.cs`, `src/Str.Api/Program.cs` (`MapHub(...).RequireAuthorization(Policies.ViewOperation)`)
- Test: `tests/Str.Tests/DashboardAuthorizationTests.cs`

**Interfaces:**
- Consumes: `Policies`, `AuditLog.Add`, `DashboardEndpointsHost.SignedInAs`.
- Produces: cada `Map*` del dashboard con su política según la tabla del diseño; `ReviewRequest` se elimina y
  `ReviewedBy` sale de `ClaimTypes.Name` del usuario autenticado. Liberar, rechazar y registrar lote agregan su entrada
  de bitácora con `AuditLog.Add` antes del `SaveChanges` de `RunAsync`.

- [ ] **Step 1: Write the failing tests** (una `[Theory]` por fila de la tabla de permisos)

```csharp
[Theory]
[InlineData("GET", "/api/overview", null, 401)]
[InlineData("POST", "/api/inbound-bins/1/release", Roles.Duenos, 403)]
[InlineData("POST", "/api/lots", Roles.Operador, 403)]
[InlineData("POST", "/api/lots", Roles.Supervisor, 200)]
[InlineData("GET", "/api/trace/lot?code=X", Roles.Operador, 403)]
[InlineData("GET", "/api/diagnostics", Roles.Supervisor, 403)]
[InlineData("GET", "/api/diagnostics", Roles.Soporte, 200)]
[InlineData("DELETE", "/api/plc/heartbeats?station=a", Roles.Supervisor, 403)]
public async Task Each_endpoint_answers_by_role(string method, string url, string? role, int expected)
[Fact] public async Task The_release_is_recorded_with_the_signed_in_user()   // ReviewedBy == "ana", bitácora bin-released ana
[Fact] public async Task A_failed_release_leaves_no_audit_entry()            // bin inexistente → sin fila en audit_log
[Fact] public async Task The_hub_refuses_without_a_session()                 // negociación de /hubs/monitor → 401
[Fact] public async Task A_post_without_the_request_header_is_400()
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS; correr la suite completa.
- [ ] **Step 5: Commit** `git commit -m "Usuarios: cada endpoint con su rol y la liberación a nombre de quien la hizo"`.

### Task 8: Primer administrador desde el servidor

**Files:**
- Create: `src/Str.Api/Security/AdminCommand.cs`, `deploy/admin.sh`
- Modify: `src/Str.Api/Program.cs` (si `args[0] == "admin"`, corre el comando y sale sin levantar el servidor),
  `deploy/publish.sh`, `deploy/update.sh` (archivos del paquete)
- Test: `tests/Str.Tests/AdminCommandTests.cs`

**Interfaces:**
- Produces: `public static class AdminCommand { Task<int> RunAsync(string[] args, IServiceProvider services, TextReader input, TextWriter output); }`
  Subcomandos `crear <usuario> [nombre visible]` (rol `Admin`, contraseña pedida dos veces sin eco) y
  `restablecer <usuario>`. Código de salida `0` ok, `1` error, `2` uso. `deploy/admin.sh crear|restablecer <usuario>`
  carga `/etc/str/str.env` como root y ejecuta `/opt/str/api/Str.Api admin ...`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Create_makes_an_active_admin()            // input "Contraseña larga 1\nContraseña larga 1\n" → 0; usuario con rol Admin
[Fact] public async Task Mismatched_passwords_fail_without_creating()
[Fact] public async Task An_existing_user_is_not_overwritten()     // 1, "ya existe; usa restablecer"
[Fact] public async Task Reset_sets_a_new_password_and_unlocks()
[Fact] public async Task The_password_never_reaches_the_output()   // output no contiene la contraseña
```

- [ ] **Step 2–4:** Run → FAIL; implementar (sin eco con `Console.ReadKey(intercept: true)` cuando `input` es la
  consola); run → PASS. `shellcheck deploy/admin.sh`.
- [ ] **Step 5: Commit** `git commit -m "Usuarios: crear el primer administrador desde el servidor"`.

### Task 9: Administración de usuarios y consulta de la bitácora

**Files:**
- Create: `src/Str.Api/Security/UserAdminEndpoints.cs`, `src/Str.Api/Security/AuditEndpoints.cs`
- Test: `tests/Str.Tests/UserAdminTests.cs`, `tests/Str.Tests/AuditQueryTests.cs`

**Interfaces:**
- Produces (política `Administer` salvo la bitácora, que es `Audit`):
  - `GET /api/admin/users` → `UserRow[]` (`id, userName, displayName, roles, isActive, hasPin, lockedUntil`).
  - `POST /api/admin/users {userName, displayName, roles[], temporaryPassword}` → `201`; queda `MustChangePassword`.
  - `PUT /api/admin/users/{id}/roles {roles[]}`; `POST /api/admin/users/{id}/password {temporaryPassword}`;
    `POST /api/admin/users/{id}/deactivate`; `POST /api/admin/users/{id}/activate`. No hay `DELETE`.
  - Un administrador no puede quitarse a sí mismo el rol `Admin` ni desactivarse si es el único activo (`409`).
  - `GET /api/audit?user=&action=&from=&to=&limit=` (por omisión 200, máximo 1000), más reciente primero.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Creating_a_user_requires_a_temporary_password_and_audits()
[Fact] public async Task Unknown_roles_are_rejected()                     // roles ["Jefe"] → 400
[Fact] public async Task The_last_admin_cannot_be_removed()              // 409
[Fact] public async Task Deactivating_ends_the_session_on_the_next_request() // cookie del usuario → 401 tras desactivar
[Fact] public async Task The_audit_query_filters_and_orders()
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS.
- [ ] **Step 5: Commit** `git commit -m "Usuarios: administración y bitácora"`.

### Task 10: Dashboard con sesión

**Files:**
- Create: `web/src/session.ts` (`useSession`), `web/src/Login.tsx`, `web/src/ChangePassword.tsx`, `web/src/UserMenu.tsx`,
  `web/src/Users.tsx`, `web/src/AuditLog.tsx`
- Modify: `web/src/api.ts` (todas las llamadas pasan por un `request()` que agrega `X-STR-Request: 1` en las que cambian
  algo, `X-STR-Background: 1` cuando la llama un refresco automático, y ante `401` vuelve al inicio de sesión),
  `web/src/App.tsx`, `web/src/useView.ts` (vistas `usuarios` y `bitacora`; cada vista declara sus roles),
  `web/src/useOverview.ts`, `web/src/useStatus.ts` (refrescos con `background: true`), `web/src/Operation.tsx`
  (sin `user: "operador"`)

**Interfaces:**
- Consumes: `/auth/*`, `/api/admin/users*`, `/api/audit`.
- Produces: `useSession(): { me: Me | null; loading: boolean; login(u, p); logout(); refresh() }`;
  `request<T>(url, opts?: { method?, body?, background? }): Promise<T>`.

- [ ] **Step 1:** `npm run build` en verde tras cada archivo.
- [ ] **Step 2:** Con la API en `Development` y Playwright: entrar con un usuario de cada rol y comprobar que ve solo
  sus pestañas; la contraseña temporal obliga a cambiarla; quedarse en Técnico 31 minutos (con el reloj de la sesión
  acortado por configuración de prueba) cierra la sesión; Usuarios crea y desactiva; la bitácora filtra. A 400 px de
  ancho, sin errores en la consola.
- [ ] **Step 3: Commit** `git commit -m "Usuarios: inicio de sesión y administración en el dashboard"`.

### Task 11: Despliegue y documentación de la Fase 2

**Files:**
- Modify: `deploy/update.sh` (`comprobar` usa `/health/ready` en vez de `/api/overview` y `/api/status`),
  `docs/pruebas/volumen/medir-volumen.ps1` (parámetros `-Usuario` y `-Contrasena`, inicia sesión antes de medir),
  `docs/despliegue.md` (sección 3: crear el primer administrador; sección 4: lo mismo para una instalación existente),
  `docs/operacion.md`, `docs/preguntas-abiertas.md` (E3 respondida), `CLAUDE.md`, ADR `0022-usuarios-y-roles.md`
- [ ] **Step 1:** Probar `update.sh` en el contenedor de systemd de una versión de `main` a esta rama: migra, arranca,
  `comprobar` pasa con `/health/ready`, `admin.sh crear` funciona, el dashboard pide sesión.
- [ ] **Step 2: Commit** `git commit -m "Usuarios: despliegue y documentación"`.

---

## Fase 3: Estación de línea, PIN y pantalla fija

### Task 12: Dispositivos registrados

**Files:**
- Create: `src/Str.Infrastructure/Identity/Device.cs`, migración `AddDevices`, `src/Str.Api/Security/DeviceEndpoints.cs`
- Modify: `src/Str.Api/Security/AuthSetup.cs` (principal de dispositivo), `src/Str.Api/Security/Policies.cs`
- Test: `tests/Str.Tests/DeviceTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class Device { long Id; string Name; DeviceKind Kind; string[] Views; DateTimeOffset CreatedAt; DateTimeOffset? RevokedAt; }`
    con `enum DeviceKind { LineStation, FixedScreen }`; tabla `devices`, `Name` único (100).
  - `public sealed record DeviceInfo(long Id, string Name, DeviceKind Kind, string[] Views);` va en `Me.Device`.
  - Claims del principal de dispositivo: `str:device` (id), `str:device-kind`, `str:views`. Roles virtuales
    `Device:LineStation` / `Device:FixedScreen` para las políticas (`ViewOperation` los acepta; `Health` acepta
    `FixedScreen` si `Views` incluye `salud`).
  - `POST /api/admin/devices {name, kind, views[]}`; `GET /api/admin/devices`; `POST /api/admin/devices/{id}/revoke`;
    `POST /api/admin/devices/{id}/register-this` (el administrador, desde ese dispositivo: cierra su sesión y deja la del
    dispositivo, 30 días). `Views` de pantalla fija: subconjunto de `["operacion","salud"]`.
  - La validación revisa `RevokedAt` como máximo cada 60 s.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task Registering_this_device_swaps_the_admin_session_for_the_device()
[Fact] public async Task A_line_station_sees_operation_but_not_trace()       // overview 200; trace 403
[Fact] public async Task A_fixed_screen_only_gets_its_views()                // views ["operacion"] → /api/overview 200, /api/trace/lot 403, POST release 403
[Fact] public async Task A_revoked_device_is_out_within_60_seconds()         // FakeTimeProvider +61 s → 401
[Fact] public async Task Fixed_screen_views_outside_the_list_are_rejected() // ["tecnico"] → 400
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS.
- [ ] **Step 5: Commit** `git commit -m "Estaciones: dispositivos registrados"`.

### Task 13: PIN y liberación desde la estación

**Files:**
- Create: `src/Str.Api/Security/PinService.cs`, `src/Str.Api/Security/StationPinAlerts.cs`
- Modify: `src/Str.Api/Endpoints.cs` (liberar y rechazar aceptan PIN desde una estación), `src/Str.Api/Status/HealthRules.cs`
  y `SystemStatus.cs` (componente `stations`), `src/Str.Api/Security/UserAdminEndpoints.cs` (`POST /api/admin/users/{id}/pin`),
  `src/Str.Api/Security/AuthEndpoints.cs` (`POST /auth/pin {current?, new}` para el propio usuario)
- Test: `tests/Str.Tests/PinTests.cs`

**Interfaces:**
- Produces:
  - `public enum PinResult { Ok, Wrong, Locked, NoPin, NotAllowed }`
  - `public sealed class PinService(UserManager<StrUser> users, TimeProvider time) { Task SetAsync(StrUser u, string pin); Task<(PinResult Result, StrUser? User, DateTimeOffset? Until)> VerifyAsync(string userName, string pin); }`
    El PIN es `^[0-9]{6}$`; se guarda con `IPasswordHasher<StrUser>`. `NotAllowed` si el usuario no está activo o no
    tiene `Operador` ni `Supervisor`.
  - `public sealed class StationPinAlerts(TimeProvider time) { void Failed(long deviceId); IReadOnlyList<string> Alerting(); }`
    (10 fallos en 10 minutos por estación; en memoria).
  - Desde una estación: `POST /api/inbound-bins/{id}/release|reject {userName, pin}`; `401 {error}` si el PIN falla,
    `423 {error, until}` si está bloqueado. `GET /api/station/people` → `{userName, displayName}[]` de operadores y
    supervisores activos con PIN.
  - Límite por estación (política `"pin"`): 30 intentos de PIN por minuto por dispositivo; el siguiente `429`. Es un
    freno a un script, no a la gente: una estación normal no se acerca.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task The_right_pin_releases_in_the_operators_name()      // ReviewedBy "luis", bitácora con Device "Recepción 1"
[Fact] public async Task Five_wrong_pins_lock_only_that_user_for_15_minutes() // 6.º intento 423; luis +15 min → ok
[Fact] public async Task A_locked_operator_does_not_stop_the_supervisor()    // luis bloqueado; ana (Supervisor) libera desde la misma estación → 200
[Fact] public async Task Ten_failures_in_ten_minutes_turn_the_station_red_but_it_keeps_working()
[Fact] public async Task A_pin_must_be_six_digits()                          // "12345", "abcdef" → 400
[Fact] public async Task A_pin_from_a_pc_session_is_not_accepted()           // sesión de persona con {userName, pin} → la libera la persona, no el PIN
[Fact] public async Task Owners_cannot_release_even_with_a_pin()             // Duenos con PIN → NotAllowed, 403
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS.
- [ ] **Step 5: Commit** `git commit -m "Estaciones: liberar y rechazar con PIN"`.

### Task 14: Salud sola para la pantalla fija

**Files:**
- Modify: `src/Str.Api/Endpoints.cs` (`GET /api/health`, política `Health`: solo `Components` de `SystemStatus`)
- Test: en `DeviceTests.cs`: `The_health_endpoint_carries_no_configuration()` (la respuesta no tiene `config` ni
  `downtimes`) y `A_fixed_screen_with_salud_gets_health_but_not_operation()` (views `["salud"]` → `/api/health` 200,
  `/api/overview` 403).
- [ ] **Steps:** test → FAIL → implementar → PASS → commit `"Estaciones: salud sin configuración para la pantalla fija"`.

### Task 15: Dashboard de estación, pantalla fija y Registrar lote

**Files:**
- Create: `web/src/StationRelease.tsx` (lista de nombres y teclado de PIN), `web/src/Devices.tsx`, `web/src/RegisterLot.tsx`
- Modify: `web/src/App.tsx` (modo estación y modo pantalla fija según `me.device`), `web/src/Operation.tsx`
  (Registrar lote para `Supervisor`; en estación, Liberar/Rechazar abren `StationRelease`), `web/src/UserMenu.tsx`
  (cambiar PIN), `web/src/Users.tsx` (asignar PIN), `web/src/Simulator.tsx` (quitar Registrar lote)
- [ ] **Step 1:** `npm run build` en verde.
- [ ] **Step 2:** Playwright con una pantalla táctil emulada (perfil de tablet): registrar el dispositivo como
  estación, liberar con nombre y PIN; PIN equivocado muestra cuántos intentos quedan; bloqueado muestra hasta cuándo; un
  supervisor libera mientras el operador está bloqueado; la pantalla fija muestra solo sus vistas y no tiene botones;
  Registrar lote solo aparece al supervisor. Los botones del teclado miden al menos 64 px.
- [ ] **Step 3: Commit** `git commit -m "Estaciones: pantallas de la estación, la pantalla fija y Registrar lote"`.

### Task 16: Documentación de la Fase 3

**Files:** `docs/despliegue.md` (registrar estaciones y pantallas), `docs/operacion.md` (PIN bloqueado, alerta de
estación), `CLAUDE.md`, ADR `0023-estacion-de-linea-y-pin.md`.
- [ ] **Commit** `git commit -m "Estaciones: documentación"`.

---

## Fase 4: Claves de equipos, puerto de integraciones y Simulador

### Task 17: Claves del PLC

**Files:**
- Create: `src/Str.Infrastructure/Identity/EquipmentKey.cs`, migración `AddEquipmentKeys`,
  `src/Str.Api/Security/EquipmentKeys.cs`, `src/Str.Api/Security/EquipmentKeyEndpoints.cs`
- Modify: `src/Str.Api/Endpoints.cs` (`MapIntegrations`), `src/Str.Api/Status/HealthRules.cs` (PLC en rojo si
  `Integrations:RequireKeys` es `false`)
- Test: `tests/Str.Tests/EquipmentKeyTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class EquipmentKey { long Id; string Station; string Prefix; byte[] Hash; DateTimeOffset CreatedAt; DateTimeOffset? RevokedAt; }`
    tabla `equipment_keys`; índice único `(Station)` filtrado a `revoked_at IS NULL` (una clave vigente por estación).
  - Clave: `strk_` + 32 bytes aleatorios en base64url; se guarda `SHA-256` (alta entropía: no hace falta un hash lento);
    `Prefix` = primeros 8 caracteres, para reconocerla en la pantalla.
  - `public enum KeyCheck { Ok, Missing, Invalid, WrongStation }`;
    `public sealed class EquipmentKeys { Task<KeyCheck> CheckPlcAsync(string? presentedKey, string? station, CancellationToken ct); }`
    con caché de 60 s y comparación en tiempo constante.
  - Header `X-STR-Key`. Todos los endpoints `/integrations/plc/*` (provisional, v1 y latido) lo exigen si
    `Integrations:RequireKeys` es `true` (por omisión). Rechazo: `401 {error}`, `PlcRejections.RecordAsync(endpoint, 401, station, requestId, motivo)`
    y bitácora `equipment-rejected`. En el latido, el rechazo tampoco marca la estación como viva.
  - `GET /api/admin/equipment-keys`, `POST /api/admin/equipment-keys {station}` → `{key}` una sola vez,
    `POST /api/admin/equipment-keys/{id}/revoke`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task A_read_without_key_is_401_and_creates_no_bin()
[Fact] public async Task The_key_of_station_A_does_not_work_for_station_B()   // WrongStation → 401, sin bin
[Fact] public async Task A_revoked_key_stops_within_60_seconds()
[Fact] public async Task The_plain_key_is_returned_once_and_never_stored()    // en la base solo Hash y Prefix
[Fact] public async Task With_RequireKeys_off_requests_pass_and_the_PLC_shows_red()
[Fact] public async Task Rejections_by_key_show_in_the_technical_view()       // RecentAsync incluye StatusCode 401
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS (las pruebas de `PlcReceptionTests` y `PlcHeartbeatTests`
  mandan la clave; no se debilita ninguna aserción).
- [ ] **Step 5: Commit** `git commit -m "Equipos: claves del PLC"`.

### Task 18: Clave del Sizer en la ruta del callback

**Files:**
- Modify: `src/Str.Api/Endpoints.cs` (`POST /integrations/sizer/events/{key}`; la ruta sin clave solo si
  `Integrations:RequireKeys` es `false`), `src/Str.Integrations.Sizer/SizerOptions.cs`
  (`public string? CallbackKey => …` último segmento de `CallbackUrl` si su ruta es `/integrations/sizer/events/{key}`),
  `src/Str.Api/Status/StatusConfig.cs` y `DiagnosticReport.cs` (enmascarar), `src/Str.Api/appsettings.json` solo para
  `Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics=Warning` y `Microsoft.AspNetCore.Routing=Warning`
- Test: `tests/Str.Tests/SizerCallbackEndpointTests.cs`

**Interfaces:**
- Produces: `public static string MaskCallbackUrl(string? url)` en `StatusConfig` → `…/integrations/sizer/events/****`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task The_callback_with_the_right_key_is_ingested()
[Fact] public async Task A_wrong_key_is_401_and_not_ingested()
[Fact] public async Task The_old_route_is_404_while_keys_are_required()
[Fact] public async Task The_key_never_appears_in_logs_diagnostics_or_status()  // logger de prueba, /api/diagnostics y /api/status no contienen la clave
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS. Probar con el emulador del Sizer si acepta `https://` en el
  callback y anotar el resultado en `docs/integraciones/sizer.md`.
- [ ] **Step 5: Commit** `git commit -m "Equipos: clave del Sizer en el callback"`.

### Task 19: El puerto 5080 solo para integraciones

**Files:**
- Create: `src/Str.Api/Security/PortRules.cs`
- Modify: `src/Str.Api/Program.cs`
- Test: `tests/Str.Tests/PortRulesTests.cs`

**Interfaces:**
- Produces: `public static class PortRules { void Use(WebApplication app); }` con `Integrations:Port` (por omisión
  `5080`): en ese puerto solo `/integrations/*` y `/health`; lo demás `404`. En los otros puertos, `/integrations/*` →
  `404`. Sin `Integrations:Port` (desarrollo con un solo puerto), no filtra. Los requests a `/integrations/*` con cuerpo
  de más de 64 KB responden `413` (`IHttpMaxRequestBodySizeFeature`).

- [ ] **Step 1: Write the failing tests** (TestServer con un middleware de prueba que fija `Connection.LocalPort`)

```csharp
[Theory]
[InlineData(5080, "/integrations/plc/v1/heartbeat", false)]
[InlineData(5080, "/health", false)]
[InlineData(5080, "/api/overview", true)]
[InlineData(5080, "/", true)]
[InlineData(443, "/integrations/plc/v1/heartbeat", true)]
[InlineData(443, "/api/overview", false)]
public async Task Each_port_serves_only_its_part(int port, string path, bool expect404)
[Fact] public async Task An_integration_body_over_64_KB_is_413()
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS.
- [ ] **Step 5: Commit** `git commit -m "Equipos: el puerto de integraciones no sirve el dashboard"`.

### Task 20: Simulador por HTTPS (opción B)

**Files:**
- Create: `src/Str.Api/SimulatorEndpoints.cs`
- Modify: `src/Str.Api/Endpoints.cs` (`MapSimulation` sigue solo en `Development`), `src/Str.Api/Status/HealthRules.cs`
  (componente `simulator`: rojo mientras esté encendido), `src/Str.Api/Security/AuthEndpoints.cs`
  (`Me.SimulatorEnabled`), `web/src/api.ts`, `web/src/Simulator.tsx`, `web/src/useView.ts`
- Test: `tests/Str.Tests/SimulatorEndpointsTests.cs`

**Interfaces:**
- Produces: `Simulator:Enabled` (por omisión `false`). Con política `Simulator` y el interruptor encendido (si no,
  `404`): `POST /api/sim/plc/read` (cuerpo `PlcReadBody` sin `station`), `POST /api/sim/plc/weight`,
  `POST /api/sim/plc/outbound` (contrato provisional). El servidor los mete con `PlcReception`/`PlcEventIngestor` como la
  estación `simulador`, por el inbox con clave única, y anota `simulator-step` en la bitácora.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact] public async Task With_the_switch_off_the_simulator_is_404_even_for_admin()
[Fact] public async Task A_supervisor_cannot_use_the_simulator()              // 403
[Fact] public async Task A_simulated_read_goes_through_the_inbox_as_station_simulador() // bin con Station "simulador"
[Fact] public async Task Each_step_is_audited_with_who_did_it()
[Fact] public async Task While_on_the_technical_view_shows_it_red()
```

- [ ] **Step 2–4:** Run → FAIL; implementar; run → PASS; Playwright: el Simulador solo aparece a soporte y
  administrador con el interruptor encendido, y sus tres pasos funcionan.
- [ ] **Step 5: Commit** `git commit -m "Equipos: el Simulador va por HTTPS con sesión"`.

### Task 21: Despliegue y documentación de la Fase 4

**Files:**
- Modify: `deploy/str.env.example` (`Integrations__RequireKeys=true`, `Integrations__Port=5080`,
  `Simulator__Enabled=false`, `Sizer__CallbackUrl` con `<clave>` y cómo generarla con `openssl rand`),
  `docs/despliegue.md` (reglas de firewall con `ufw` para 5080 desde las IP del PLC y del Sizer; crear las claves antes
  de exigirlas; puesta en marcha con `RequireKeys=false`), `docs/integraciones/plc-contrato-v1.md` (header `X-STR-Key`,
  `401` tratado como `503`), `docs/preguntas-abiertas.md` (preguntas nuevas al mecatrónico: header y HTTPS),
  `docs/operacion.md`, `CLAUDE.md`, ADR `0024-claves-de-equipos.md`
- [ ] **Step 1:** Prueba en el contenedor de systemd: actualizar desde la Fase 3, crear una clave del PLC, mandar una
  lectura con `curl` al 5080 con y sin clave, y comprobar que el dashboard no responde en 5080.
- [ ] **Step 2: Commit** `git commit -m "Equipos: despliegue y documentación"`.
