# 0007. Simular el flujo antes de conectar la planta

**Estado:** aceptada (25 de noviembre de 2026)

## Contexto
El Sizer de la planta se instala y configura al final, y el PLC aún no tiene protocolo definido.

## Decisión
Construir el flujo completo contra simuladores: el de TOMRA para el Sizer, uno propio para el PLC
y un adaptador de log para el ERP. Lo que la planta no ha respondido se fija como supuesto provisional,
configurable y marcado en el código.

## Consecuencias
- El desarrollo no espera a la línea.
- Hay supuestos que pueden cambiar; la lista vive en `CLAUDE.md` y en el README.
- Nada de la planta va fijo en el código: salidas, lotes y reglas son configuración o datos.
