# 0011. Revisión automática de los pull requests con Claude

**Estado:** aceptada (30 de noviembre de 2026)

## Contexto
STR mezcla reglas que es fácil romper sin notarlo: una transacción por evento, avisos después del commit, claves de
idempotencia, índices `UNIQUE` y las restricciones de uso del Sizer. No hay CI que compile ni pruebe, y la revisión
la hace una sola persona.

## Decisión
- Cada pull request hacia `main` pasa por el workflow `Claude Code Review`, el mismo que usa TienditApp, adaptado a
  STR. Cuatro revisores con Opus, uno por área, corren en paralelo y comentan en las líneas de cada hallazgo.
- Un job junta los resultados en un solo comentario con los conteos BLOCKER, MAJOR y MINOR. Su check queda en rojo
  con algún BLOCKER o si parte del diff quedó sin revisar.
- Lo que cuenta como BLOCKER está en la sección «Reglas de revisión» de `CLAUDE.md`.
- La revisión no modifica archivos, no aprueba ni fusiona.

## Consecuencias
- Cada push a un PR que no es borrador cuesta hasta cuatro sesiones de Opus del límite de la cuenta.
- Necesita el secreto `CLAUDE_CODE_OAUTH_TOKEN` y la app de GitHub de Claude instalada en el repositorio.
- Un PR que cambia el workflow no se revisa a sí mismo: el cambio se prueba en el siguiente PR.
- La revisión humana sigue siendo necesaria. El detalle de cómo funciona está en
  [revision-automatica.md](../revision-automatica.md).
