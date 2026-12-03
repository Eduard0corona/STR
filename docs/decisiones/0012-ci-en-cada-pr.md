# 0012. CI que compila y prueba cada pull request

**Estado:** aceptada (3 de diciembre de 2026)

## Contexto
La revisión automática con Claude ([ADR 0011](0011-revision-automatica-de-los-pr.md)) lee el código, pero nada lo
compila ni corre las pruebas: un PR que rompe la compilación o una regla de trazabilidad solo se nota si alguien corre
`dotnet test` a mano. Las pruebas necesitan PostgreSQL real, y el frontend se revisa con `tsc` al construirlo.

## Decisión
El workflow `CI` (`.github/workflows/ci.yml`) corre en cada pull request, en cada cambio en `main` y a mano:
- **Backend:** restaura, compila en Release con `-warnaserror` y corre `dotnet test`. Las pruebas levantan PostgreSQL
  con Testcontainers en el Docker del runner y construyen la base con las migraciones.
- **Frontend:** `npm ci` y `npm run build`, que revisa los tipos con `tsc --noEmit` antes de construir.
- Las actions van fijadas a un commit, igual que en el workflow de revisión.

## Consecuencias
- Un PR que no compila, que rompe una prueba o que cambia el modelo de EF sin su migración queda en rojo.
- Una advertencia nueva también lo deja en rojo, incluida una vulnerabilidad que NuGet descubra en un paquete: puede
  aparecer en un PR que no tocó paquetes, y se atiende subiendo la versión, como se hizo con Testcontainers.
- A diferencia de la revisión con Claude, este workflow sí corre en el PR que lo modifica.
- El CI no cubre lo que necesita equipos reales: el Sizer, el PLC y el ERP siguen probándose con simuladores y en planta.
