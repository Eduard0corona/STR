# Documentación de STR

| Documento | Para qué |
|---|---|
| [arquitectura.md](arquitectura.md) | Componentes del sistema y cómo se conectan. |
| [instalacion-planta.md](instalacion-planta.md) | La instalación en planta de punta a punta: datos que hay que juntar, red, servidor, STR, usuarios, Sizer, PLC, la lista para la primera fruta y la referencia de todas las opciones. |
| [instalacion-windows-pruebas.md](instalacion-windows-pruebas.md) | El servidor de pruebas de la planta en Windows, con PostgreSQL en Docker Desktop: lo que cambia respecto a Linux. |
| [despliegue.md](despliegue.md) | Instalar, actualizar, operar y respaldar STR en el servidor de planta. |
| [operacion.md](operacion.md) | Qué hacer cuando algo falla, por síntoma, y qué mandar a soporte. |
| [flujo.md](flujo.md) | Las tres etapas de la línea y qué hace STR en cada una. |
| [glosario.md](glosario.md) | Términos de la planta, del Sizer y del código. |
| [preguntas-abiertas.md](preguntas-abiertas.md) | Lo que falta definir con la planta y las respuestas ya recibidas. |
| [integraciones/sizer.md](integraciones/sizer.md) | Endpoints de la API del Sizer y cuáles usa STR. |
| [integraciones/plc.md](integraciones/plc.md) | Contrato provisional del PLC. |
| [integraciones/plc-estados.md](integraciones/plc-estados.md) | Propuesta de estados de la recepción para revisar con el mecatrónico (M12). |
| [integraciones/plc-contrato-v1.md](integraciones/plc-contrato-v1.md) | Propuesta del contrato STR–PLC por API REST, revisada con el mecatrónico el 19 de diciembre de 2026 (ADR 0019 y 0023); lo marcado *Por confirmar* sigue abierto. |
| [decisiones/](decisiones/) | Una decisión de diseño por archivo (ADR). |
| [pruebas/](pruebas/) | Guiones y resultados de las pruebas: en planta, con sus capturas, y de carga. |
| [prompts-claude-code.md](prompts-claude-code.md) | Prompts para continuar el trabajo con Claude Code. |
| [revision-automatica.md](revision-automatica.md) | Revisión automática de los pull requests con Claude. |

## Reglas

1. Una decisión de diseño solo cuenta si tiene su archivo en `decisiones/`.
2. Las respuestas de la planta se copian textuales y con fecha en `preguntas-abiertas.md`.
3. Si un cambio de código altera un contrato o un flujo, el mismo commit actualiza el documento.
4. La documentación de TOMRA es confidencial: aquí solo van resúmenes propios, nunca copias.
