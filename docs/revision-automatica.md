# Revisión automática de los pull requests

Cada pull request hacia `main` pasa por el workflow `Claude Code Review` (`.github/workflows/claude-code-review.yml`)
al abrirse, al recibir commits, al reabrirse y al salir de borrador. Los PR hacia otra rama, en borrador, desde un
fork o de Dependabot no se revisan. Es la misma configuración que usa TienditApp, adaptada a las capas y las reglas de STR.
La decisión está en el [ADR 0011](decisiones/0011-revision-automatica-de-los-pr.md).

## Cómo revisa

- Cuatro revisores corren en paralelo, uno por área, cada uno en su job `review (<área>)` con Claude Opus
  (`--model opus`, el alias que sigue a la versión más nueva):

  | Área | Rutas |
  |---|---|
  | `domain-application` | `src/Str.Domain`, `src/Str.Application` |
  | `infrastructure-integrations-api` | `src/Str.Infrastructure`, `src/Str.Integrations.*`, `src/Str.Api` |
  | `tests` | `tests` |
  | `web-and-rest` | `web`, `docs`, `.github` y lo demás |

  Una sola sesión que revisa todo un diff grande tiende a recorrerlo por encima y no reportar nada. Un revisor por
  área lee su parte a fondo.
- Cada revisor lee el diff de su área sin archivos generados (`.claude-review/diff.patch`, desde la base común con
  `main`, como lo muestra GitHub) y puede leer cualquier archivo del head del PR como contexto. El prompt le pide
  buscar bugs, no confirmar reglas: por cada función, consulta, endpoint, componente o prueba que cambia, qué le puede
  llegar (vacíos, límites, el mismo evento dos veces, ids del Sizer que se reinician, eventos en desorden, varios
  lotes activos, dos workers a la vez, el Sizer o el ERP caídos, rutas de error) y si el resultado es correcto.
- Revisa contra [`CLAUDE.md`](../CLAUDE.md) (reglas de diseño, [reglas de revisión](../CLAUDE.md#reglas-de-revisión),
  restricciones del Sizer, supuestos provisionales y preguntas abiertas), [arquitectura](arquitectura.md),
  [flujo](flujo.md), [integraciones](integraciones/) y los ADR que el PR agrega o cambia. Deja un comentario en la
  línea de cada hallazgo nuevo, con su escenario, y no repite los que ya están en el PR.
- Cada revisor trabaja solo, sin subagentes (`--disallowedTools "Agent,Task"`): los subagentes corren en segundo plano
  y el resumen se puede entregar antes de que alguno termine. El paralelismo viene de los jobs.
- Solo puede leer el checkout, correr `gh pr view` y comentar en línea. No modifica archivos, no aprueba ni fusiona:
  la revisión humana sigue siendo necesaria.

## El resultado

- El job `claude-review` junta los resultados en un solo comentario del PR: los conteos (BLOCKER, MAJOR, MINOR), una
  sección por área con sus hallazgos o, sin hallazgos, los casos de más riesgo que siguió, y las áreas sin cambios. El
  comentario se actualiza en cada ejecución.
- El check queda en rojo con algún BLOCKER, si parte del diff quedó sin revisar o si la revisión de un área falló. En
  esos dos últimos casos el comentario dice «Revisión incompleta», lista lo que faltó y sus conteos cubren solo lo
  revisado. Salvo en un PR que cambia el workflow (ver abajo), un check verde es una revisión completa y sin BLOCKER.
- Lo que cuenta como BLOCKER está en las [reglas de revisión](../CLAUDE.md#reglas-de-revisión) de `CLAUDE.md`.
- Para comprobar un «sin hallazgos», el paso `Show what Claude read` de cada área lista lo que Claude leyó, buscó y
  comentó (rutas, patrones y comandos, sin el contenido) y las llamadas que los permisos le negaron.
- Si la llamada a Claude falla (token inválido o vencido, límite de uso, modelo no disponible), la action solo dice que
  Claude no devolvió `structured_output`; el motivo real queda en el paso `Show why Claude failed` del job del área.

## Archivos generados

No entran al diff de ningún revisor ni cuentan como sin revisar, aunque Claude los liste:
`**/Migrations/*.Designer.cs` y `**/Migrations/*ModelSnapshot.cs`, que genera EF Core al crear una migración. La
migración misma (`Up` y `Down`) sí se revisa. El CI los comprueba de forma indirecta: las pruebas construyen la base
con las migraciones y fallan si el modelo no coincide con el snapshot ([ADR 0012](decisiones/0012-ci-en-cada-pr.md)).

## Requisitos y límites

- Necesita el secreto `CLAUDE_CODE_OAUTH_TOKEN` del repositorio (lo da `claude setup-token`) y la app de GitHub de
  Claude instalada en el repositorio, con la que publica los comentarios en línea.
- Son hasta cuatro sesiones de Opus por ejecución (un área sin cambios no llama a Claude): consumen bastante más del
  límite de uso de la cuenta que una sola sesión con el modelo por omisión.
- La action solo corre si el workflow del PR es idéntico al de `main`. En un PR que lo cambia, el comentario dice que
  Claude no corrió y el check sale en verde sin revisión. El cambio se prueba hasta el siguiente PR después del merge.
- Las áreas están en dos lugares del workflow: la matriz del job `review` y `REVIEW_AREAS` del job `claude-review`,
  que sirve para notar un área cuyo job no dejó resultado. Si se cambian, cámbialas en los dos: un área que solo está
  en `REVIEW_AREAS` cuenta como fallida.
