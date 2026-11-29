# 0008. Dashboard en React con SignalR

**Estado:** aceptada (23 de noviembre de 2026)

## Contexto
El dashboard debe reflejar la línea sin recargar la página, e incluye pantallas de operador.

## Decisión
Frontend en React. SignalR solo avisa que algo cambió; el estado se pide completo a la API REST.

## Consecuencias
- Un aviso perdido o duplicado no desincroniza la pantalla.
- Al reconectar se vuelve a pedir el estado.
- Cuando crezca el volumen habrá que pedir solo la parte que cambió.
