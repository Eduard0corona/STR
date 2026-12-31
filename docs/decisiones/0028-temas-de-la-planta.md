# 0028. Temas de color para toda la planta

Fecha: 30 de diciembre de 2026. Estado: aceptada y construida. Probada en un contenedor y en el navegador, no en los
monitores de la planta.

## Contexto

El dashboard tenía una sola paleta, clara. Se pidió que los dueños del negocio puedan elegir los colores. En la línea, el
verde, el ámbar y el rojo no son decoración: dicen si un bin puede seguir.

## Decisión

- **Un tema para toda la planta** (decisión del usuario, 30 de diciembre de 2026): usuarios, pantallas registradas e
  inicio de sesión. Todos ven lo mismo, y un monitor no necesita su propio ajuste.
- **Lo elige el rol Dueños**, en la vista «Apariencia» (política `ChooseTheme`). Es lo único que ese rol cambia en STR.
  Un administrador que lo necesite se da el rol.
- **Seis temas cerrados, no colores libres:** Petróleo (el de antes), Cobalto, Ciruela, Grafito, Noche y Alto contraste.
  Con un selector libre se podría dejar la línea con texto que no se lee.
- **Los colores de estado no son parte del tema.** Verde, ámbar y rojo quieren decir lo mismo en todos; solo cambia el
  tono, para leerse sobre fondo oscuro o con más contraste. Por eso ningún acento es verde, naranja ni rojo. Una marca de
  esos colores iría en el logotipo, que todavía no existe en STR.
- **`ThemePaletteTests` lee `web/src/themes.css`** y exige 4.5 a 1 para el texto, 3 a 1 para el borde de los campos,
  distancia entre el acento y los estados, y que la API, las paletas y el selector tengan la misma lista.
- **Se ve antes de aplicarlo.** Elegir un tema lo muestra solo en ese navegador, hasta aplicarlo o descartarlo. Salir de
  la vista lo descarta.
- **Una tabla de una sola fila**, `plant_theme`: la crea la migración y una restricción (`id = 1`) impide otra.
- **`GET /api/theme` no pide sesión**, porque el inicio de sesión también lleva el tema. Contesta solo su nombre, no quién
  lo eligió. `PUT /api/theme` guarda el tema y su entrada en la bitácora (`theme-changed`) en la misma transacción, y
  después del commit avisa por el tiempo real (`theme`): las pantallas abiertas cambian sin recargar. Elegir el que ya
  está no anota ni avisa nada.

## Consecuencias

- Una pantalla que solo muestra la salud no tiene tiempo real: cambia en su siguiente consulta, a los 15 s o menos. Un
  inicio de sesión que ya estaba abierto cambia al entrar o al recargar.
- El navegador recuerda el último tema. Si STR no contesta, se queda con ese y no muestra un error por el color.
- Un tema nuevo se agrega en tres lugares: `PlantTheme.Names`, `web/src/themes.css` y `web/src/theme.ts`. Si falta uno, la
  prueba falla.
- El borde de los campos ahora se distingue en todos los temas; antes tenía un contraste de 1.39 a 1.
- Un color fijo en un componente no cambiaría con el tema: se usan las variables o las clases de Tailwind que salen de
  ellas (`bg-surface`, `text-muted`), y la paleta propia de Tailwind está quitada.

## Alternativas

- **Un tema por usuario:** cada quien vería algo distinto, no serviría de identidad de la empresa, y los monitores, que no
  tienen usuario, necesitarían otro ajuste.
- **Ponerlo en `str.env`:** cambiarlo pediría entrar al servidor y reiniciar STR, algo que un dueño no hace.
