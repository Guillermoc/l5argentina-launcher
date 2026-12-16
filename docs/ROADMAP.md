# ROADMAP — L5Argentina Launcher

Qué falta. **Se lee al empezar cualquier sesión**, junto con [index/OVERVIEW.md](index/OVERVIEW.md).

Leyenda: ⏳ en curso/esperando · 🔜 próximo · ⬜ pendiente · ⏸️ diferido · 🔁 recurrente · ✅ hecho.

**Estado hoy (2026-11-30):** publicada la **v0.11.0** (2026-11-07): **"Descargar novedades (N)"**
baja de una todos los packs de imágenes pendientes ([ADR-065](DECISIONS.md#adr-065)), y
System.Text.Json pasa a 10.0.11. Desde v0.10.0 la pantalla inicial **busca novedades en segundo
plano** sin trabarse, con una sola regla de descargas —la base Comunidad y el catálogo se bajan solos,
todos los packs de imágenes son manuales con aviso, Samurai Extended como recomendado— y tope de 15 s
por manifest ([ADR-064](DECISIONS.md#adr-064)); y el arte con DPI asimétrico ya no se ve en franjas
([ADR-063](DECISIONS.md#adr-063)). En `main`, sin publicar: la **ayuda de reglas** en el detalle de
carta ([ADR-066](DECISIONS.md#adr-066)); falta la prueba manual y sacar la versión. El exe sale **sin
firma**: SignPath no lo aprobó (SEC-6).
**Foco actual:** probar y publicar la ayuda de reglas; SEC-6 (sin firma: falso positivo de Defender).

> Auditado contra el código, los tags y los docs el 2026-11-30 (`gunso:MET-5`). Falta asignarles ID
> a los ítems ⬜ de §2-4.

---

## 1. Seguridad

> **Decisión de priorización (modelo de amenaza del mantenedor, [ADR-015](DECISIONS.md#adr-015)):**
> lo crítico es que el launcher **no comprometa la PC** del usuario — nada de ejecución de código,
> troyanos ni borrado de archivos — y eso **ya está cubierto** (no descarga/ejecuta código, lanza el
> `.exe` del usuario, zip-slip, escrituras acotadas con backups). El hardening que solo protege la
> **integridad de los datos** ante un bucket comprometido (SEC-1/3/5) se **difiere**: el peor caso
> ahí es "datos falsos" (cartas/imágenes/que se rompa), no compromiso de la máquina.

### SEC-6 — Firmar el binario · Media · ⏳

Exe sin firmar → SmartScreen "aplicación no reconocida" (reconocido en README/SECURITY/USUARIOS).
**SignPath Foundation no lo aprobó** (2026-11-21: el proyecto es demasiado chico). El mismo día,
Defender le puso en cuarentena `L5ArgentinaLauncher.exe` a un usuario como
`Trojan:Win32/Bearfoos.A!ml`: el `!ml` es una detección heurística, no una firma de malware conocida.
Encaja con un exe sin firmar, armado con Costura.Fody (DLLs comprimidas adentro), que descarga
archivos y lanza otro proceso. Viene de `gunso:T-41`.

- ⬜ Comparar el hash del exe en cuarentena con el de la release v0.11.0 (`0c796404…c541`) para
  confirmar que es un falso positivo.
- 🔁 Reportar cada release a Microsoft como falso positivo (WDSI, como desarrollador de software).
- ⬜ Probar Costura sin compresión (o un zip con las DLLs sueltas) y completar los metadatos de versión
  del exe; medir si Defender lo sigue marcando. Ninguna de las dos cosas saca el aviso de SmartScreen.
- ⬜ Decidir si se paga **Certum Open Source Code Signing** (cloud, SimplySign, desde unos €69 por año;
  precio y elegibilidad a reconfirmar). Pide 2FA, así que se firmaría a mano en la PC antes de subir
  el asset, no en CI.
- Descartado por elegibilidad: **Azure Artifact Signing** (personas físicas solo en EE. UU. y Canadá, y
  el alta de individuos está pausada).

Los pasos de SignPath de `.github/workflows/release.yml` quedan cableados pero sin uso (se saltan sin
el secret); si se elige otra firma, se reemplazan.

### SEC-1 — Firmar el `manifest.json` · Alta (técnica) · ⏸️ diferido

**Problema.** El `sha256` de cada archivo vive en el mismo manifest que los referencia y el manifest
**no está firmado**. Si se compromete el bucket (token R2 robado) o se convence al usuario de cambiar
la URL, el atacante cambia archivo **y** hash a la vez y el launcher lo acepta. El hash solo protege
integridad en tránsito y compromisos parciales, no un origen comprometido.
Refs: `src/Services/ManifestService.cs`, `src/MainWindow.xaml.cs`.

**Fix propuesto.**
- Firma **RSA** (nativa en net48; Ed25519 exigiría BouncyCastle, +2-3 MB).
- Clave **privada offline** (no en el repo ni en el pipeline de R2); clave **pública embebida** en el exe.
- Publicar `manifest.json` + `manifest.json.sig` (firma *detached*, base64) en el bucket.
- En el launcher: bajar manifest + `.sig` (mismo confinamiento de origen) y **verificar la firma
  ANTES** de deserializar o usar cualquier `sha256`. Si no valida → abortar, igual que un hash malo.
- Entregables: verificación en `ManifestService`, clave pública en `AppConstants`, **script de
  firmado** para el mantenedor, actualizar README/SECURITY y el bucket.
- Cierra de paso **SEC-5**: solo se aceptarían manifests firmados por nuestra clave.

**Por qué está diferido:** el peor caso hoy no es ejecución de código sino datos falsos escritos en
Sun and Moon. Revisar si el bucket se vuelve crítico o si lo opera más gente.

### SEC-3 — Límites al descomprimir ZIP (anti zip-bomb) · Media · ⏸️ diferido

No hay topes de tamaño/entradas/ratio al extraer. El hash no protege (un zip-bomb tiene hash válido).
**Fix:** topes **duros en código** (no confiar en el `size` del manifest): tamaño total
descomprimido, cantidad de entradas, tamaño por entrada y ratio de compresión; abortar si se exceden.
Refs: `src/Services/ImagePackService.cs`, `src/Services/ZipUtil.cs`. *Quick win* si alguna vez molesta.
**Por qué está diferido:** solo previene DoS (llenar disco / colgar la app), no compromiso.

### SEC-5 — URL de manifest configurable a cualquier HTTPS · Media/Baja · ⏸️ diferido

Alcanza con convencer al usuario de pegar otra URL "de soporte" para tomar control de los datos.
**Fix:** lo resuelve SEC-1. Plan B si no se hace firma: warning fuerte / "modo avanzado" al cambiarla.
Ref: `src/MainWindow.xaml.cs` (Configuración).

### Hechos

- ✅ **SEC-2** — TLS solo 1.2 (`src/App.xaml.cs`), v0.1.1.
- ✅ **SEC-4** — la base `.zip` exige exactamente un `.xml` (`src/Services/ZipUtil.cs`), v0.1.1.

---

## 2. Operación / GitHub (toggles de la web — los hace el mantenedor)

- ✅ **2FA** en GitHub **y** Cloudflare (riesgo dominante del threat model). Token R2 con scope mínimo.
- ✅ Secret scanning + push protection · ✅ Private vulnerability reporting · ✅ Dependabot ·
  ✅ Branch protection en `main` — se mantiene **contra force-push y borrado**, no como gate de
  review: el flujo es push directo, sin PRs ([ADR-034](DECISIONS.md#adr-034)).
- ✅ **Dependabot al día (2026-07-26).** Se aplicaron a mano los 9 bumps pendientes (System.Text.Json
  8.0.5 → 10.0.10, Costura.Fody 5.7.0 → 6.2.0, Fody 6.8.0 → 6.9.3 y las 5 GitHub Actions). El salto
  de `System.Text.Json` **rompía la compilación** en net48 y hubo que declarar tres fachadas del
  framework a mano — ver [index/build-verificacion.md](index/build-verificacion.md).
- 🔁 **Revisar las ramas `dependabot/*` antes de cada push** (`git ls-remote origin
  'refs/heads/dependabot/*'`): con los PR deshabilitados el bot no puede avisar de otra forma
  ([ADR-034](DECISIONS.md#adr-034)). Las ramas ya aplicadas **no se borran solas**; conviene
  limpiarlas para que la próxima revisión no muestre ruido viejo.
- ⬜ Decidir si se rehabilitan los PR **solo** para que Dependabot pueda abrirlos (el flujo de trabajo
  del mantenedor seguiría siendo push directo).
- 🔁 **SHA-256 del exe en segundo canal** (web/Discord) — paso recurrente en **cada** release.

---

## 3. Producto (v2 y más adelante)

- ⬜ **Noticias y torneos.** Antes, decidir si el launcher sigue a la app, que desde la 3.6 los sirve
  como paquetes web (`paridad.md` de Gunso: "sin decidir si va al launcher"); eso choca con el "nunca
  WebView" de abajo. Si no los sigue: definir el formato de los `.md` y la sección `news` del manifest; render
  markdown → `FlowDocument` con Markdig (**nunca** WebView). Placeholder ya presente en la UI y
  `NewsService`/`NewsEntry` como stubs. Borrador de spec:
  [functional/noticias-v2-borrador.md](functional/noticias-v2-borrador.md).
- ✅ **Mantenimiento del manifest.** Ya no es del launcher: desde el 2026-11-28 la base sale como el
  paquete `launcher_db` del pipeline de DB y Tools, y Tools reescribe el manifest de `sunandmoon/` al
  promover a production (`db:DAT-23`, ADR-018 de DB, `tools/docs/BUCKET.md`). La firma del manifest
  sigue en SEC-1.
- ⬜ Histórico de versiones / changelog de la base (nice-to-have).

---

## 4. Pendientes por dominio

**Buscador** ([index/buscador.md](index/buscador.md))
- ✅ Filtrar por un conjunto cualquiera —lista, mazo, favoritas u ocultas— desde un solo selector
  ([ADR-045](DECISIONS.md#adr-045)).
- ✅ Chip "Solo holdings iniciales" (`onlyInitialHoldings`): el motor y su golden estaban desde el
  principio, faltaba el chip.
- ✅ Resumen de filtros activos al lado del contador, con el detalle a un click.
- ✅ Click derecho sobre una celda = copiar el arte a tamaño completo.
- ✅ Zoom de la grilla en tres tamaños de celda.
- ✅ Previsualización con **Alt**: pasar sobre una carta la abre grande al lado del cursor.
- ✅ Favoritas salió del selector de conjuntos (ya tenía chip propio y `★` por celda).
- ✅ **Ayuda de reglas** en el detalle de carta (sin publicar): bloques y citas de los reglamentos
  con link al sitio, desde el `ayuda_reglas` del manifest de transición del pool
  ([ADR-066](DECISIONS.md#adr-066), `gunso:AYU-1`). `ayuda_reglas` 3.6.0 ya está en production
  (2026-11-29): falta la prueba manual y sacar la versión.
- ⬜ **Filtro por designador con el ícono adentro de la negrita** (`<b>Battle, [BOW]:</b>`, también
  `[PAY n]`; unas 547 cartas desde la próxima `cards_db`): sumar el patrón `Designador, [` en
  `CardSearchEngine.cs:89-90` y, en `CatalogImporter.cs:32`, cortar en la coma antes del ícono. Con un
  golden de esa forma. Prioridad Alta: tiene que salir antes o junto con esa `cards_db`
  (`gunso:T-58`, `gunso#4`).
- ⬜ **Los checkbox de Stats no muestran qué hacen** (`gunso:T-61`, tester, 2026-11-30). Alta,
  próxima versión. Al lado de Fuerza, Costo, Honor req. y Honor personal se ve un cuadrado sin texto.
  En el código tienen contenido (`+*`, `*`, `−`) y tooltip (`CardFilterPanel.xaml.cs:417-425`,
  `:454-461`), pero en la captura no se ve: probablemente lo corta el ancho del panel (sin verificar).
  Que el label se vea siempre ("incluir +*") o un encabezado sobre la columna, y revisar el ancho mínimo.
- ⬜ **Marcar favorita mueve la lista y no da feedback** (`gunso:T-63`, tester, 2026-11-30). Alta,
  próxima versión. `ToggleFavorite` llama siempre a `Recompute()` (`SearchWindow.xaml.cs:1472-1479`),
  aunque "Solo favoritas" no esté activo: probable origen del salto. Recalcular solo con ese filtro
  activo (lo mismo para ocultas) y conservar el scroll; la `★` visible en la celda siempre que sea
  favorita, no solo en el overlay del mouse (sin verificar cómo se ve hoy).
- ⬜ **Autocompletado de keywords navegable con el teclado** (`gunso:T-62`, tester, 2026-11-30). Media,
  próxima versión si entra. Hoy Tab o flecha abajo eligen la primera opción, la escriben y cierran la
  lista. Flechas para moverse sin cerrar, Enter o Tab confirman, Escape cierra sin elegir. Lo mismo en
  keywords excluidas y en el selector de mazos.
- ⬜ **Texto de la carta seleccionable en el detalle** (`gunso:T-64`, tester, 2026-11-30). Media, próxima
  versión si entra. Nombre, texto, flavor y demás son `TextBlock` (`CardDetailPanel.xaml:59-86`), que no
  se seleccionan. Un `RichTextBox` de solo lectura sin borde que conserve las negritas, o un botón
  "copiar texto" al lado de "copiar imagen".
- ⬜ **De dónde salen las keywords sueltas "Experienced 2 Matsu Nimuro"** (`gunso:KW-1`, paso 1). Alta.
  El autocompletado las muestra, pero el `filters.json` de DB las agrupa desde el 2026-09-18 (filters
  3.4.3). La lista se arma con `filters.keywords` (`CatalogImporter.cs:68-72`): ver qué `filters` le
  llega al launcher por el pool, o si la captura del tester era de un catálogo viejo.
- ⬜ Contador de cartas en el selector de conjunto (hoy solo se ve en la solapa Listas del editor).
- ⬜ Renombrar una lista desde la barra del Buscador (hoy hay que ir a la ventana de Mazos).
- ⬜ `Ctrl+click` para agregar también desde la vista de tabla (hoy solo en la grilla, donde el
  overlay se puede leer; en la tabla sigue el doble click) — ver [ADR-041](DECISIONS.md#adr-041).

**Mazos** ([index/mazos.md](index/mazos.md))
- ✅ Listas editables con el mismo editor que los mazos, como `.txt` de `Lists\`
  ([ADR-045](DECISIONS.md#adr-045)).
- ✅ Recorte: bajar una carta a 0 la conserva en el mazo, grisada, en vez de borrarla
  ([ADR-046](DECISIONS.md#adr-046)).
- ✅ Selector de mazo colgado del **título**: buscar conjuntos por nombre o por carta, ordenar por
  recientes o alfabético, filtrar por clan y por estado de armado
  ([ADR-047](DECISIONS.md#adr-047), [ADR-051](DECISIONS.md#adr-051)).
- ✅ Paneles agrupados **por objeto**: izquierda el mazo abierto (**Filtros | Stats**), derecha la
  carta ([ADR-051](DECISIONS.md#adr-051)).
- ✅ Pasada sobre las botoneras de las dos ventanas ([ADR-050](DECISIONS.md#adr-050)) y paneles
  ajustables con el mouse.
- ✅ Buscador y Mazos **abren** juntos como un solo espacio de trabajo (cerrar el editor cierra solo el
  editor; `Ctrl+D` lo reabre) ([ADR-052](DECISIONS.md#adr-052)).
- ✅ Botón **lado a lado** (`⫞`): Buscador 70 % / editor 30 %, en vista Lista y todo colapsado.
- ✅ Las miniaturas aparecen al abrir y al scrollear: cola propia de decodificación en vez de los
  bindings `IsAsync` de WPF, que las despachaban a cuentagotas ([ADR-053](DECISIONS.md#adr-053)).
- ✅ **Los filtros del Buscador, adentro del mazo**: el panel se extrajo a un control compartido
  (`CardFilterPanel`) en vez de copiarlo, y la caja de texto acepta los prefijos `tx.`/`k.`/`c.`/`t.`
  ([ADR-058](DECISIONS.md#adr-058)).
- ✅ **Etiquetas**: clasificar las cartas del mazo y verlas agrupadas en pilas, con la carta
  compartida **en todas las suyas** (cada pila muestra el paquete completo), chips de filtro
  (unión/cruce) y puntitos de color sobre cada carta ([ADR-057](DECISIONS.md#adr-057)).
- ⬜ **Cerrar el editor de mazos deja sin forma visible de reabrirlo** (`gunso:T-59`, tester,
  2026-11-30). Alta, próxima versión. Con el Buscador abierto, el botón del launcher solo lo trae al
  frente (`MainWindow.xaml.cs:483-488`) y en el Buscador la única forma es `Ctrl+D`
  (`SearchWindow.xaml.cs:988`), que nada anuncia: el botón "Mazos" se sacó y el nombre del mazo es una
  etiqueta (`SearchWindow.xaml:510-524`). Que el botón del launcher reabra la mitad que falte, y un
  control visible en el Buscador para abrir Mazos (con `Ctrl+D` en el tooltip). Revisar ADR-052.
- ⏸️ Goldfish (sandbox de testeo) — fuera de alcance; la spec del handoff lo cubre si se quiere.
- ⏸️ Grupos de usuario (carpetas de mazos) — no portados. `deck_card_groups` (un grupo excluyente por
  carta) queda descartado: las etiquetas cubren el caso con un modelo mejor.
- ✅ **Ajuste de oro**: el orden por coste usa el que se **paga** —regla del clan del stronghold
  (−2 propio / +2 otro clan grande), ajustable a mano de −3 a +3 por carta— y la regla se recalcula
  sola contra el stronghold del momento, y las personalidades se agrupan por coste efectivo
  ([ADR-059](DECISIONS.md#adr-059)).
- ⬜ Etiquetar **varias cartas a la vez** (selección múltiple en el centro del editor). Hoy es carta
  por carta; clasificar un mazo ya armado de 50 pide esto.
- ⬜ Etiquetas globales, compartidas entre mazos (hoy son de cada mazo, que es lo que se decidió en
  [ADR-057](DECISIONS.md#adr-057)). Solo si aparece la necesidad real de reusar la clasificación.
- ✅ Export PDF: grilla 3×3 a tamaño real para imprimir proxies, con copias ajustables por carta
  ([ADR-049](DECISIONS.md#adr-049)); A3 apaisado como tercera hoja, 6×3 = el doble por hoja
  ([ADR-061](DECISIONS.md#adr-061)).
- ✅ El `.txt` del juego admite proxies (`Proxy <tipo>: `) y ediciones entre paréntesis: se leen y
  se conservan sin tocarlas, y los starter holdings salen siempre marcados como proxy
  ([ADR-060](DECISIONS.md#adr-060)).
- ⬜ Buscador embebido en el editor (hoy el flujo es "Buscador `+`/`−` sobre el mazo activo").
- ⬜ Favoritas y ocultas **dentro** del editor. Hoy se filtran desde el Buscador y se copian a una
  lista con `⎘`; editarlas ahí adentro pediría una capa de indirección sobre todo `DeckWindow` para
  algo que no es un archivo.
- ⬜ **Menú contextual en el editor de mazos** (`gunso:T-2`, Guillermo, 2026-08-12; triado el
  2026-12-15). Media. Click derecho sobre las cartas del editor con copiar y las opciones de la carta
  en general. En el Buscador el click derecho ya copia el arte: decidir si el editor hace lo mismo o
  abre el menú.

**Ventanas**
- ⬜ **El botón lado a lado (`⫞`) también en la barra del Buscador** (`gunso:T-7`, usuario, 2026-08-12;
  triado el 2026-12-15). Alta. Hoy está solo en el editor (`src/Views/DeckWindow.xaml:275`, handler en
  `DeckWindow.xaml.cs:627`), aunque acomoda las dos ventanas con
  `SearchWindow.ApplySideBySideLayout()` (`SearchWindow.xaml.cs:553`): desde el Buscador no hay cómo
  dispararlo. Es chico: el mismo botón y la misma llamada en la otra barra. Cruza con el lado a lado
  acoplado (`gunso:T-60`, abajo).
- ✅ Mínimos bajados a 720×520 y **modo angosto**: bajo 1000 DIP los paneles laterales se cierran y
  los rieles se apagan.
- ✅ Zoom en cuatro tamaños (`－`/`＋` y **Ctrl + rueda**) y previsualización con **Alt** en las
  **dos** ventanas.
- ✅ Botón `?` con el listado de atajos de teclado y mouse en ambas ventanas.
- ✅ Segundo escalón de angostura: bajo 900 DIP se esconde lo accesorio de la barra, y los mínimos
  bajaron a 460 para que el 30 % del layout lado a lado entre sin irse de pantalla.
- ⬜ **Lado a lado acoplado** (`gunso:T-60`, tester, 2026-11-30). Media, después de la próxima versión,
  con un ADR. Hoy `⫞` pone las ventanas a 70 % / 30 % una vez y después cada una es libre: si se achica
  el Buscador, el editor no lo sigue. Dos caminos: (a) en modo lado a lado, una ventana escucha el
  cambio de tamaño de la otra y mantiene el borde pegado; (b) una sola ventana con divisor, que choca
  con ADR-052.
- ⬜ Previsualización con Alt en la vista de **tabla** del Buscador (hoy solo en la grilla).

**Launcher**
- ✅ El acceso a Cartas y mazos salió del grupo de utilidades del header y quedó al lado de JUGAR.
- ✅ El pack de imágenes propio dejó de aparecer duplicado en el overlay de packs
  ([ADR-048](DECISIONS.md#adr-048)).
- ✅ La pantalla avisa si hay algo pendiente —o dice **"Todo al día"**—, sin tener que abrir el modal
  de packs. Un pack en versión 1.0 no cuenta como novedad ([ADR-054](DECISIONS.md#adr-054)).
- ✅ Los packs de imágenes son una sola familia y el pool dice cuáles hay: un pack nuevo de la
  comunidad aparece solo, sin tocar el launcher ni el manifest ([ADR-055](DECISIONS.md#adr-055)).
- ✅ Un pack **nuevo** avisa aunque salga en 1.0: `knownImagePacks` separa "nunca lo vimos" de "nunca
  lo bajaste", con siembra en la primera vista para no inventar novedades
  ([ADR-056](DECISIONS.md#adr-056)).
- ✅ **Una sola regla de descargas** y la pantalla no se traba al abrir: la base Comunidad y el
  catálogo se bajan solos en segundo plano, todos los packs —también Samurai Extended, ahora
  "recomendado"— son manuales con aviso, y cada manifest tiene un tope de 15 s
  ([ADR-064](DECISIONS.md#adr-064)).
- ✅ **"Descargar novedades (N)"** al lado del botón de packs: baja de una todos los pendientes, con
  confirmación y el total en MB ([ADR-065](DECISIONS.md#adr-065)).
- ⬜ **El launcher se cierra al terminar el primer arranque** (v0.11.0). Prioridad Alta: es lo primero
  que ve un usuario nuevo (`gunso:T-52`, 2026-11-29). Al tocar CONTINUAR guarda la configuración y la
  base Original, pero se cierra en vez de abrir la ventana principal; al abrirlo de nuevo anda. Causa
  probable, leyendo el código (no se depuró): `App.xaml.cs:58` abre `FirstRunWindow` con `ShowDialog()`
  como única ventana y, con `ShutdownMode` por defecto (`OnLastWindowClose`), la app se cierra antes del
  `new MainWindow(config).Show()`. Arreglo posible: `OnExplicitShutdown` durante el primer arranque y
  `OnMainWindowClose` después de mostrar `MainWindow`. Sumar una prueba del primer arranque. **Al
  publicar el arreglo, sacar el recuadro rojo del bug del instructivo del launcher en `web/recursos/`.**
- ⬜ El aviso de novedades podría abrir el listado de packs con un click (hoy hay que ir al botón).
- ⬜ Cancelar una descarga de packs a mitad de camino (ni el pack suelto ni la tanda tienen cómo).
- ⬜ El zip del pack recomendado que dejaba JUGAR en `cache\` ya no se usa: limpiarlo. Verificado el
  2026-11-30: `SyncImagesAsync` lo baja a `cache\<archivo>` (`LauncherEngine.cs:181`) y nada lo borra;
  hoy solo lo llama el self-test. Los packs del listado sí se borran al aplicarse.

**Estado del usuario**
- ⬜ Aviso al usuario cuando una actualización de la base deja nombres sin resolver (hoy esas
  entradas se descartan en silencio) — ver [ADR-044](DECISIONS.md#adr-044).
- ⬜ Escribir el contrato del `cards_db.json` en `technical/contratos/` (qué puede cambiar entre
  versiones sin romper el estado del usuario: los `id` sí, los **nombres no**).

**URLs / operación**
- ⬜ `DefaultManifestUrl` apunta al subdominio `r2.dev` del bucket: pasarlo a un dominio propio. Cruza
  con la app, Tools y DB, que usan la misma URL: `gunso:T-53`. `ReleasesPageUrl` (GitHub Releases)
  queda. **Revisar antes de la próxima versión** (Guillermo, 2026-12-12): si el dominio nuevo ya
  existe, esa versión sale apuntando a él. `r2.dev` además sirve `tools/` a cualquiera y saltea el
  anti-hotlink del gateway (verificado el 2026-12-12). El default solo cambia para instalaciones
  nuevas: la URL queda guardada en la configuración del usuario (`ConfigService.cs:36-37`), así que
  hace falta migrarla.

---

## 5. Releases publicadas

| Versión | Fecha | Contenido |
|---|---|---|
| v0.1.0 | 2026-06-14 | v1 funcional (detección, manifest, descarga verificada, backups, aplicar base, lanzar, aviso de update) + rediseño visual + i18n + self-test + repo público/MIT/SECURITY/dependabot. |
| v0.1.1 | 2026-06-14 | SEC-2 (TLS 1.2), SEC-4 (un solo `.xml`), ajustes de textos. |
| v0.2.0 | 2026-07-07 | Buscador de cartas (MVP → V3), packs de imágenes y catálogo desde el pool. |
| v0.3.0 | 2026-07-11 | Mazos (deckbuilder) + V4 del Buscador + fixes de rendimiento. |
| v0.4.0 | 2026-07-26 | Pasada de UX: taxonomía de controles (rieles de colapso, pestañas adosadas, segmentados, menús), ventanas acotadas al área de trabajo, arte de carta redondeado y sin marco, listas manejadas desde la barra, diálogos propios (fuera los `MessageBox`), confirmación al cerrar, `Ctrl+click` para agregar al mazo, copiar imagen al portapapeles y **un solo mazo activo** con la ventana de Mazos como fuente de verdad. |
| v0.6.0 | 2026-07-28 | **Conjuntos de cartas**: listas editables con el mismo editor que los mazos, como `.txt` en `Lists` ([ADR-045](DECISIONS.md#adr-045)); identidad del estado del usuario **por nombre de carta** y no por id, con migración de `usercards.json` ([ADR-044](DECISIONS.md#adr-044)); **recorte** de cartas ([ADR-046](DECISIONS.md#adr-046)); panel de abrir conjuntos con orden, clan y **estado de armado** ([ADR-047](DECISIONS.md#adr-047)); chip de holdings iniciales, resumen de filtros activos, zoom de grilla en 4 tamaños, previsualización con **Alt**, copiar imagen con click derecho, listado de atajos (`?`), ventanas **lado a lado** y adaptación a ventanas angostas; el pack de imágenes propio dejó de duplicarse ([ADR-048](DECISIONS.md#adr-048)) y el acceso a Cartas y mazos quedó junto a JUGAR. |
| v0.7.0 | 2026-07-31 | **Exportar el mazo a PDF** para imprimir proxies, 3×3 a tamaño real y escrito a mano sin librería ([ADR-049](DECISIONS.md#adr-049)); Buscador y Mazos abren juntos como un **espacio de trabajo** y las ventanas que abren otra la corren en diagonal ([ADR-052](DECISIONS.md#adr-052)); paneles **agrupados por objeto** y ajustables con el mouse ([ADR-051](DECISIONS.md#adr-051)); pasada sobre las botoneras ([ADR-050](DECISIONS.md#adr-050)); miniaturas con **cola propia de decodificación** en vez de `IsAsync` ([ADR-053](DECISIONS.md#adr-053)); el launcher **avisa si hay novedades** o dice "Todo al día", con los packs de imágenes como una sola familia ([ADR-054](DECISIONS.md#adr-054), [ADR-055](DECISIONS.md#adr-055), [ADR-056](DECISIONS.md#adr-056)). |
| v0.8.0 | 2026-08-03 | **Etiquetas de las cartas del mazo**: clasificarlas y verlas agrupadas en pilas, con la carta compartida en todas las suyas, color elegible y filtro por unión o cruce ([ADR-057](DECISIONS.md#adr-057)); **los filtros del Buscador adentro del editor**, con el panel extraído a un control compartido y los prefijos `tx.`/`k.`/`c.`/`t.` en la caja de texto ([ADR-058](DECISIONS.md#adr-058)). |
| v0.9.0 | 2026-08-28 | **Ajuste de oro por carta**: el orden por coste usa el que se paga según el clan del stronghold, ajustable a mano, con las personalidades agrupadas en escalones de coste efectivo ([ADR-059](DECISIONS.md#adr-059)); **proxies y ediciones del `.txt`** de Sun and Moon se leen y se conservan, con los starter holdings marcados ([ADR-060](DECISIONS.md#adr-060)); **hoja A3 apaisada** en el export a PDF, el doble de cartas por hoja ([ADR-061](DECISIONS.md#adr-061)); el desempate de orden por Set ya no asume `.jpg` ([ADR-062](DECISIONS.md#adr-062)). |
| v0.10.0 | 2026-11-07 | **Búsqueda de novedades en segundo plano**: la pantalla inicial ya no se traba al abrir; la base Comunidad y el catálogo se bajan solos y JUGAR solo aplica la base; **todos los packs de imágenes son manuales**, con Samurai Extended marcado como recomendado y avisado aunque esté en 1.0; tope de 15 s por manifest, pedidos en paralelo ([ADR-064](DECISIONS.md#adr-064)). El arte con DPI asimétrico se renormaliza al decodificar y deja de verse en franjas ([ADR-063](DECISIONS.md#adr-063)). |
| v0.11.0 | 2026-11-07 | **"Descargar novedades (N)"** en la pantalla inicial: baja de una todos los packs de imágenes pendientes —lo mismo que cuenta el aviso—, con confirmación y total en MB ([ADR-065](DECISIONS.md#adr-065)). System.Text.Json 10.0.10 → 10.0.11 (Dependabot). |
