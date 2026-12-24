# El catálogo: `cards_db`, `rules` y `filters`

Los produce DB y los reparte el pool. El launcher ya instalado baja el catálogo nuevo **solo**, sin que
el usuario actualice nada: un cambio de datos llega a todas las versiones a la vez. Esto dice qué se puede
cambiar.

## Lo que no puede cambiar

- **El `name` de una carta.** Es su identidad en los mazos (`.txt`), las listas, las favoritas y las ocultas
  ([ADR-044](../../DECISIONS.md#adr-044)). Renombrarla la saca de donde estaba. Si una carta sale con otro
  nombre, se conservan las dos y la vieja lleva `replacedBy` ([ADR-068](../../DECISIONS.md#adr-068)).
- **Borrar una carta** tiene el mismo efecto. En un mazo queda como línea no reconocida y en las favoritas se
  conserva el nombre: no se pierde, pero no se ve.

## Lo que sí puede cambiar

- **Los `id`**: no se guardan en ningún lado.
- **Campos nuevos**: el lector los ignora.
- Stats, texto, keywords, impresiones y legalidades. Ojo con el **formato** del texto, que el motor lee:

| El motor busca | Dónde | Si cambia |
|---|---|---|
| `<b>Battle:</b>`, `<b>Battle, [BOW]:</b>` | filtro por designador | Hasta la v0.11.0 solo se entiende la primera forma: con la segunda, la carta no sale en el filtro |
| La palabra al principio de la habilidad | keywords de acción | igual que arriba |
| `Experienced…`, `Soul of …` | familias de keywords | una variante nueva hay que sumarla en DB (`familyOf`) y en el motor |

## Campos opcionales

| Campo | Desde | Sin él |
|---|---|---|
| `replacedBy` (carta) | DB ADR-019 | las dos versiones aparecen como cartas distintas |
| `keywords[].cards`, `keywordsFrequentOver` (`filters`) | DB ADR-020 | sugerencias en orden alfabético |
