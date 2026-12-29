# Índice — build, verificación, CI y release

Estado actual del toolchain. Dominio: `src/L5ArgentinaLauncher.csproj`, `src/SelfTest.cs`,
`nuget.config`, `.github/workflows/`.

---

## Build

```sh
dotnet build src/L5ArgentinaLauncher.csproj -c Debug
dotnet run  --project src/L5ArgentinaLauncher.csproj
dotnet build src/L5ArgentinaLauncher.csproj -c Release    # exe único en src/bin/Release/net48/
```

- **Target `net48`** con csproj SDK-style: el runtime viene preinstalado en Windows 10/11, así que
  los usuarios no instalan nada ([ADR-002](../DECISIONS.md#adr-002)).
- `Microsoft.NETFramework.ReferenceAssemblies` evita depender del Developer Pack del sistema.
- ⚠️ **Fachadas del framework declaradas a mano.** El csproj referencia explícitamente
  `System.Net.Http`, `System.IO.Compression` y `System.IO.Compression.FileSystem`. Los proyectos
  SDK-style sobre .NET Framework **no** las referencian por defecto: hasta `System.Text.Json` 8.x
  llegaban de arrastre por su cadena de dependencias, y al actualizar a 10.x dejaron de llegar. Sin
  ellas no compilan `ManifestService`/`DownloadService` (`HttpClient`) ni
  `ZipUtil`/`ImagePackService`/`CatalogStore` (`ZipArchive`, `ZipFile`). Si aparece un `CS1069` o un
  `CS0012` hablando de un ensamblado "reenviado", es esto: se agrega la fachada, no se cambia el
  código.
- **Costura.Fody** embebe los DLLs → un solo `.exe` (~8 MB, sin comprimir: ADR-073). Se distribuye **solo el exe**; los
  `.dll`/`.pdb`/`.exe.config` que quedan al lado no hacen falta ([ADR-003](../DECISIONS.md#adr-003)).
- `nuget.config` (raíz) fija nuget.org explícitamente porque el config global de la máquina de dev
  estaba vacío.
- La versión se bumpea en **dos lugares a la vez**: `<Version>` del csproj y
  `AppConstants.LauncherVersion`.

**Sobre `dotnet` en la máquina de dev:** hay un SDK global (`C:\Program Files\dotnet`, hoy 10.0.301)
y también uno user-local en `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe` (instalado cuando no había
SDK global). Cualquiera compila el proyecto; CI usa `8.0.x`.

---

## Self-test (solo DEBUG)

```sh
src/bin/Debug/net48/L5ArgentinaLauncher.exe --selftest C:\ruta\reporte.txt
```

> El exe es **WinExe**: desde PowerShell hay que esperarlo con `Start-Process -Wait` para leer el
> exit code (0 = todo verde). El reporte de texto queda en la ruta indicada.

`SelfTest.Run` setea `L5A_DATA_ROOT` a una carpeta temporal y monta un **bucket falso + instalación
falsa** en `%TEMP%`: ejercita el pipeline real sin tocar nada del usuario, y limpia al terminar.

**463 checks** ([ADR-011](../DECISIONS.md#adr-011)):

| Bloque | Cubre |
|---|---|
| Pipeline (~86 con los del Buscador no-golden) | `VersionUtil`; parseo del manifest (incl. `latest_version` snake_case); `ResolveFileUri` (relativa OK, otro origen rechazado, `../` rechazado); descarga con hash correcto / hash mal → aborta y **no deja archivo**; base `.zip` con exactamente un `.xml`; la predescarga de la base Comunidad no toca el `database.xml` ([ADR-064](../DECISIONS.md#adr-064)); zip-slip rechazado; backup Original + backups con timestamp; manifest del pool y `ResolveSameOriginUrl`; catálogo y `FilterPresetStore`. |
| Packs de imágenes y pendientes (**19**) | La regla de [ADR-054](../DECISIONS.md#adr-054): `IsInitialPackVersion` normaliza `1`/`1.0`/`1.0.0` y rechaza cualquier otra; un pack 1.0 sin descargar **no** es pendiente y no entra en el conteo; uno republicado (1.1) sí; `GetPendingSummary` reporta "todo al día" cuando no hay nada. La de [ADR-055](../DECISIONS.md#adr-055): la lista trae **todos** los `type=images` (el incluido no se esconde), `IsBundledPack` lo reconoce por sha256 y solo a ese, y aplicarlo por JUGAR deja también el registro por id — o el listado lo volvería a ofrecer. Y la de [ADR-056](../DECISIONS.md#adr-056): la primera vista del pool **siembra** los packs conocidos (estrenar la versión no inventa novedades), un pack que aparece después es novedad **aunque esté en 1.0**, y descargarlo lo saca del conteo. Y la de [ADR-064](../DECISIONS.md#adr-064): el recomendado sin bajar es pendiente aunque esté en 1.0, y un 1.0 común sigue sin serlo. |
| Ayuda de reglas y manifest de transición (`RunRulesHelpTests`, **28**) | El lector de `ayuda_reglas.json` ([ADR-066](../DECISIONS.md#adr-066)): parsea `schema` 1 ignorando campos desconocidos; bloques en el orden de `b`, salteando un índice fuera de rango, una cita sin sección o sin reglamento y el bloque que se queda sin citas; párrafos por `\n\n`; los términos `t` van con el último bloque; `schema` mayor, sin `schema`, JSON roto o archivo que falta → sin ayuda y sin excepción; carta ausente → nada. El armado del link: host fijo, rechaza rutas que podrían cambiar de host, relativas o con query, y un ancla rara se escapa. El manifest de transición: ante un id repetido manda el principal; de punta a punta la ayuda se baja a `cache/catalog/` con hash verificado y `CatalogStore` la carga; si el de transición está roto el principal carga igual; una ayuda con hash malo se descarta en silencio sin frenar al resto del catálogo. Y los nombres de archivo del catálogo: una versión del manifest con separadores, `..` o caracteres raros se saltea sin escribir fuera de `cache/catalog/` ni frenar al resto (`gunso:T-48`). |
| Dominio propio del bucket (**6**) | La URL `r2.dev` de un manifest pasa al dominio propio, solo si el manifest vino de ahí; la guardada de fábrica se migra y la del usuario no ([ADR-071](../DECISIONS.md#adr-071)). |
| Golden Buscador | **53 casos** generados con la lógica real de la app Android (criteria serializado + ids esperados; `orderMatters` decide secuencia vs conjunto). |
| Golden deckbuilder | **25 casos** replicando la secuencia exacta de `DeckRunner.kt` (mismos mazos "Golden N", string exacto del export). |
| Persistencia de mazos | Round-trip del `.txt` de Sun and Moon, `DeckLibrary` (rename/delete/activo/duplicados), resolución tolerante de nombres. |
| Proxies y ediciones del `.txt` (`RunDeckProxyTests`, **21**) | El prefijo `Proxy <tipo>: ` y la edición entre paréntesis del formato del juego ([ADR-060](../DECISIONS.md#adr-060)): se leen sobre la carta y se reescriben igual; un tipo fuera de los doce no es prefijo y la línea queda cruda; la misma carta con y sin prefijo **no** se fusiona —son dos destinos distintos en la mesa— y la segunda sobrevive verbatim; los starter holdings salen con `Proxy holding: ` y el stronghold no; una lista se escribe sin la marca. Y el portapapeles: el export **sin** marcadores queda idéntico (es el que usa duplicar mazo), con marcadores los lleva, pegarlo de vuelta entra limpio y duplicar un mazo con starter holdings no pierde cartas. Y el borde del import: `Nx` se traduce a `N` (lo único que entiende el import portado), las cabeceras `#` quedan intactas y un `.txt` del juego pegado entra completo. |
| Conjuntos de cartas (`RunCardSetTests`, **21**) | Listas como `.txt` de `Lists\` (nunca en `Decks\`, tope 1, `3x` recortado al cargar, borrado que no toca el mazo homónimo); `SetInList` vs `AddCard` (la semántica portada intacta, la de listas sin slot ni banlist); `usercards.json` v1→v2 (traducción de ids, respaldo, listas a `.txt`) y la prueba de fuego de [ADR-044](../DECISIONS.md#adr-044): se barajan los ids del catálogo y las favoritas siguen apuntando a la misma carta. |
| Recorte (`RunTrimTests`, **14**) | `quantity=0` conserva la entrada; no cuenta en total ni export; **no** se escribe en el `.txt` del juego pero sobrevive al reinicio vía `decksmeta.json`; el `+` rescata conservando `sortOrder`; "limpiar recortadas"; el `.txt` manda sobre la marca del sidecar; una lista nunca guarda recortadas ([ADR-046](../DECISIONS.md#adr-046)). |
| Estado de armado (`RunDeckStateTests`, **10**) | `IsDeckComplete`: vacío → pendiente; slots + stronghold sin cartas → pendiente; un solo lado en rango → pendiente; 40/40 → terminado; sacar el stronghold o pasarse de 50 lo devuelve a pendiente; un slot cubierto por una **recortada** no cuenta; una lista nunca está terminada ([ADR-047](../DECISIONS.md#adr-047)). |
| Etiquetas (`RunDeckTagTests`, **27**) | Van al sidecar por **nombre de carta** y jamás al `.txt` del juego; una etiqueta sin cartas sobrevive al reinicio; las asignaciones vuelven en el orden del vocabulario; al agrupar, la carta de dos etiquetas aparece **en las dos pilas**, cada pila dice cuántas comparte y los conteos por pila **no** suman el mazo (se solapan, [ADR-057](../DECISIONS.md#adr-057)); el filtro "alguna" vs "todas"; renombrar arrastra las asignaciones y rechaza un nombre ya usado; borrar la etiqueta no saca la carta; una recortada conserva las suyas y sacarla con `✕` las limpia; duplicar el mazo se las lleva; las listas también las guardan; y la prueba de fuego de [ADR-044](../DECISIONS.md#adr-044): se barajan los ids del catálogo y la etiqueta sigue en la misma carta ([ADR-057](../DECISIONS.md#adr-057)). |
| Link para la web (`RunDeckLinkTests`, **16**) | El txt del link y el export son los mismos que genera la web con el mismo mazo (`tests/fixtures/compartir/`, los generó `lista.js`); mazo o lista, portada, notas con forma de conteo, mazo vacío. Y leer uno recibido: adentro de un mensaje, cortado, de otra cosa, como mazo y como lista, sumado a uno que ya tiene cartas, y lo que no entra. |
| Ajuste de oro (`RunDeckGoldTests`, **27**) | La regla de [ADR-059](../DECISIONS.md#adr-059) sobre el ejemplo que la motivó —tres personalidades de coste 8 impreso en un mazo escorpión: 6, 8 y 10 pagados, y en ese orden—; shadowlands y las facciones menores **no** pagan el sobrecosto; el stronghold no se ajusta (la regla es solo de personalities); con el modo apagado el coste es el impreso y sin stronghold la regla no ajusta nada; el ajuste manual gana sobre la regla y **Volver a la regla** devuelve el automático; los topes (±3 al fijarlo, piso en 0 al pagarlo); va al sidecar por **nombre de carta** y jamás al `.txt`, y lo que sale de la regla **no** se materializa ahí; round-trip del modo y los overrides; sacar la carta limpia su ajuste y duplicar el mazo se lo lleva; y la que sostiene la decisión: **cambiar el stronghold re-ajusta el mazo entero** sin tocar carta por carta. Los escalones de coste de Personality: una sección por coste efectivo de menor a mayor, las que terminan costando lo mismo caen juntas, es una **partición** (cada carta en una sola sección, los conteos suman), invertir el orden por coste da vuelta los escalones y el coste variable (★) queda al final en los dos sentidos. |
| Prefijos de la barra (`RunBarPrefixTests`, **10**) | `CardFilterPanel.ParseBar`, el parser que comparten la barra del Buscador y la caja del editor de Mazos ([ADR-058](../DECISIONS.md#adr-058)): sin prefijo es nombre; `tx.`/`k.`/`c.`/`t.` con su valor; **`tx.` gana sobre `t.`** (o "tx.algo" sería el tipo "x.algo"); el prefijo no distingue mayúsculas pero el valor se conserva tal cual; vacío y `null` no explotan; un nombre que empieza con K no se confunde con `k.`. |
| Designador con ícono (`RunDesignatorIconTests`, **4**) | La forma `<b>Battle, [BOW]:</b>` (y con dos íconos): la encuentra el filtro por designador, sin matchear la palabra suelta, y las keywords de acción salen iguales que sin el ícono (`gunso:T-58`). |
| Familia Experienced (`RunExperiencedFamilyTests`, **4**) | La opción `Experienced` encuentra y excluye a todas sus variantes, sin `Inexperienced` ni `Soul of … Experienced`; las demás keywords siguen exactas. |
| Cartas reemplazadas (`RunReplacedCardTests`, **12**) | Un MRP con otro nombre ([ADR-068](../DECISIONS.md#adr-068)): sale solo la más nueva, hereda ediciones e impresiones, se la encuentra por el nombre viejo y los stats son los suyos; un vínculo roto no esconde la carta; en favoritas y mazos la vieja sigue estando. |
| Edición e id de impresión (`RunPrintingIdTests`, **7**) | `CardSearchEngine.PrintingIdOf`/`EditionOf`, el desempate de `SortField.SET`: recorta la extensión del archivo sea cual sea (antes asumía `.jpg` a fuego — un pack con otro formato de imagen dejaba la extensión pegada al id); mismo resultado que antes para `.jpg`, así que no mueve los 53 golden del Buscador; `null` no explota. |
| Exportación a PDF (`RunPdfExportTests`, **44**) | Geometría de la hoja (A4/Carta 3×3, carta de 179×249 pt = 63×88 mm reales, margen de 1 mm; A3 apaisado 6×3 = el doble, [ADR-061](../DECISIONS.md#adr-061)); nombre de archivo saneado; reparto en hojas (incl. A3); expansión de copias; lectura del SOF del JPEG (dimensiones, componentes, baseline). Del archivo emitido: cabecera y `%%EOF`, `/MediaBox` (A4, Carta y A3), **cada offset del `xref` cae exacto en su objeto**, el JPEG de una carta repetida se embebe una sola vez, la Y espejada ubica la primera carta arriba, y la carta sin imagen sale como placeholder ([ADR-049](../DECISIONS.md#adr-049)). No necesita fixtures: genera su propio JPEG. |
| Cancelar una descarga (`RunCancelDownloadTests`, **2**) | Contra un servidor local que se cuelga a mitad de archivo: corta en el momento y no deja nada a medias. |
| Lado a lado acoplado (`RunSideBySideTests`, **12**) | Quién sigue a quién al cambiar un tamaño, el mínimo de cada ventana y que mover una las separe ([ADR-069](../DECISIONS.md#adr-069)). Y qué paneles laterales se ven según el ancho ([ADR-074](../DECISIONS.md#adr-074)). Geometría pura. |
| Previsualización con Alt (`RunHoverPreviewTests`, **9**) | La geometría de `HoverPreviewPlacer.ComputePosition`, con un solo invariante: **el cursor nunca cae adentro del popup** (si cae, el popup tapa la celda, salta su `MouseLeave` y arranca un parpadeo infinito — el bug que tenía contra el borde derecho). Casos de borde derecho, borde inferior y esquina, más un **barrido de la pantalla entera con paso de 8 px** y el caso patológico de un área de trabajo más chica que el propio popup ([ADR-052](../DECISIONS.md#adr-052)). Geometría pura: no necesita UI ni fixtures. |

Los golden leen sus fixtures de `tests/fixtures/` resolviendo la ruta hacia
arriba desde el exe (`FindRepoRelative`). Si el exe corre fuera del repo, esos bloques se **omiten**
sin fallar (aparece `SKIP` en el reporte) — al validar un cambio, verificar que el reporte diga
**0 FAIL y ningún SKIP**. El total (408 hoy) sube o baja con la batería: no es una constante.

### Costo y cadencia

Medido en la máquina de dev: build Debug incremental ≈ **1 s**, selftest ≈ **3 s** (solo existe en Debug: un Release con `--selftest` abre la ventana normal, con la configuración real), reporte de ~180
líneas. El costo no es el reloj sino el ida y vuelta repetido: por eso la verificación se agrupa al
cierre de un desarrollo en vez de correrse después de cada edición.

> **Las reglas operativas** —cuándo correrlo, qué checks se agregan, cuándo se da de baja uno— viven
> en **[`CLAUDE.md` §4](../../CLAUDE.md)** (las generales, en el bloque B de
> [`metodo/protocolo.md`](../../../../recetas/metodo/protocolo.md)), con el razonamiento en
> [ADR-032](../DECISIONS.md#adr-032) y [ADR-033](../DECISIONS.md#adr-033). Acá va solo el estado del
> harness: si las dos versiones divergen, manda `CLAUDE.md`.

En una línea: los 78 golden **nunca** se escriben a mano (se regeneran con el harness de
`tests/fixtures/*/generator/`); los checks propios crecen solo para escritura sobre la instalación o
el estado del usuario, validación de datos que vienen de la red y lógica de semántica no obvia.

La red de seguridad es CI: `build.yml` corre el selftest en cada push y PR a `main`, y **falla si
el reporte trae algún `SKIP:`** (señal de que no encontró las fixtures y se salteó los golden).

---

## Flags de debug

| Flag | Efecto |
|---|---|
| `--selftest [ruta]` | Corre el harness y termina con exit code 0/1. |
| `--buscador` | Abre el Buscador directo, sin `MainWindow` ni first-run. |
| `--mazos` | Abre el editor de Mazos directo. |
| `L5A_DATA_ROOT` (env var) | Redirige el estado **propio** (config, caché, backups, stores) a otra carpeta. También en Release: es el hook de portabilidad ([ADR-010](../DECISIONS.md#adr-010)). **No** redirige los archivos del juego, mazos incluidos — ver [../design/persistencia.md](../design/persistencia.md). |

Los tres flags están bajo `#if DEBUG`. En Release no existen.

También bajo `#if DEBUG`: el escape hatch de esquemas de `ManifestService.EnsureAllowedScheme`
(`file://` y `http://localhost`), para testear contra un bucket local.

---

## CI

| Workflow | Cuándo | Qué hace |
|---|---|---|
| `.github/workflows/build.yml` | push/PR a `main` | Build Release + build Debug + `--selftest` (falla el job si el exit code no es 0). |
| `.github/workflows/release.yml` | push de un tag `vX.Y.Z` | Build Release → (firma con SignPath **si** el secret está cargado) → SHA-256 del exe → publica exe + `.sha256.txt` en GitHub Releases. |

`.github/dependabot.yml`: NuGet + GitHub Actions, semanal. **Con los PR deshabilitados en el repo, el
bot no puede abrir ninguno**: solo empuja ramas `dependabot/*`, que no notifican nada. Para ver qué
está proponiendo: `git ls-remote origin 'refs/heads/dependabot/*'` (es también el chequeo previo a
cada push, [ADR-034](../DECISIONS.md#adr-034)). Esas ramas **no se cierran solas** cuando el bump se
aplica a mano: quedan hasta que se borren.

### Dependencias al día (2026-07-26)

| Paquete / action | Versión |
|---|---|
| `System.Text.Json` | 10.0.16 (2026-12-27) |
| `Costura.Fody` | 6.2.0 |
| `Fody` | 6.9.3 |
| `Microsoft.NETFramework.ReferenceAssemblies` | 1.0.3 |
| `actions/checkout` | v6 |
| `actions/setup-dotnet` | v5 (SDK `8.0.x`) |
| `actions/upload-artifact` | v7 |
| `signpath/github-action-submit-signing-request` | v2 |
| `softprops/action-gh-release` | v3 |

Las tres últimas viven **solo** en `release.yml`, que corre al pushear un tag: no las ejercita el CI
de cada push, así que su primera prueba real será el próximo release. Se verificó contra el
`action.yml` de cada una que los inputs y outputs que usamos siguen existiendo (en particular el
output `artifact-id` de `upload-artifact`, que alimenta a SignPath).

---

## Distribución y firma

- El exe se publica **solo en GitHub Releases**, nunca en el bucket R2
  ([ADR-009](../DECISIONS.md#adr-009)).
- El **SHA-256 del exe** se publica como segundo canal (web/Discord) — paso recurrente de cada release.
- **Firma de código:** el exe sale sin firmar. La SignPath Foundation no aprobó el proyecto
  (2026-11-21); las alternativas están en SEC-6 del [ROADMAP](../ROADMAP.md). Los pasos de SignPath de
  `release.yml` quedan cableados pero se saltan sin el secret. Por eso aparece SmartScreen
  (ver [../USUARIOS.md](../USUARIOS.md)).

---

## Decisiones que aplican

[ADR-002](../DECISIONS.md#adr-002) net48 + SDK-style ·
[ADR-003](../DECISIONS.md#adr-003) Costura ·
[ADR-004](../DECISIONS.md#adr-004) System.Text.Json ·
[ADR-009](../DECISIONS.md#adr-009) distribución del exe ·
[ADR-010](../DECISIONS.md#adr-010) `L5A_DATA_ROOT` ·
[ADR-011](../DECISIONS.md#adr-011) self-test en vez de proyecto de tests.
