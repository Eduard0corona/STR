# 0004. Outbox hacia el ERP

**Estado:** aceptada (23 de noviembre de 2026)

## Contexto
Si STR enviara al ERP dentro de la misma operación que registra el bin, una caída del ERP o de la red
detendría el registro o dejaría datos a medias.

## Decisión
El envío se guarda en `outbox_messages` en la misma transacción que el cambio de dominio.
Un worker lo entrega y reintenta con espera creciente. Cada mensaje lleva una clave de idempotencia única por destino.

## Consecuencias
- La línea no se detiene si el ERP cae; los envíos esperan.
- La entrega es "al menos una vez": el ERP debe poder reconocer la clave, o el adaptador debe consultar antes de enviar.
