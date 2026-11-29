# 0001. Monolito modular

**Estado:** aceptada (23 de noviembre de 2026)

## Contexto
STR da servicio a una sola planta, corre en un servidor Linux dentro de ella y se entrega en 16 semanas.

## Decisión
Un solo servicio desplegable y una sola base de datos, dividido en proyectos con dependencias hacia adentro.

## Consecuencias
- Se opera con poco esfuerzo: un proceso, una base, un respaldo.
- Las transacciones entre módulos son locales, lo que simplifica el inbox y el outbox.
- Si algún día se separa un módulo, los puertos ya marcan la frontera.
