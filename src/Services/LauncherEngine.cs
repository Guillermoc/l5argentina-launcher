using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using L5ArgentinaLauncher.Models;

namespace L5ArgentinaLauncher.Services
{
    /// <summary>
    /// Coordina el flujo del launcher (spec §4.1): chequeo de manifest, selección y aplicación
    /// de base (con backups), sincronización de imágenes y lanzamiento. Mantiene el estado
    /// (config + manifest cargado) para que la UI sólo orqueste y muestre.
    ///
    /// "Original" NO se hostea: es el backup local capturado en el primer arranque (spec §7).
    /// "Comunidad" (s_extended) se descarga del bucket y se verifica por SHA-256.
    /// </summary>
    public class LauncherEngine
    {
        public const string CommunityId = "community";
        public const string OriginalId = "original";

        private readonly ConfigService _configService = new ConfigService();
        private readonly ManifestService _manifestService = new ManifestService();
        private readonly DownloadService _downloadService = new DownloadService();
        private readonly DatabaseService _databaseService = new DatabaseService();
        private readonly ImagePackService _imagePackService = new ImagePackService();
        private readonly GameLauncher _gameLauncher = new GameLauncher();

        public UserConfig Config { get; }
        public Manifest Manifest { get; private set; }

        public LauncherEngine(UserConfig config)
        {
            Config = config;
        }

        // ---------------- Manifest ----------------

        public async Task LoadManifestAsync(CancellationToken ct = default)
        {
            Manifest = await _manifestService.FetchAsync(Config.ManifestUrl, ct).ConfigureAwait(false);
        }

        public bool LauncherUpdateAvailable()
        {
            var latest = Manifest?.Launcher?.LatestVersion;
            return !string.IsNullOrWhiteSpace(latest) &&
                   VersionUtil.IsNewer(latest, AppConstants.LauncherVersion);
        }

        public DatabaseEntry CommunityEntry =>
            Manifest?.Databases?.FirstOrDefault(d =>
                string.Equals(d.Id, CommunityId, StringComparison.OrdinalIgnoreCase));

        // ---------------- Base: Comunidad (descarga del bucket) ----------------

        private string CachedDatabasePath(DatabaseEntry entry) =>
            Path.Combine(AppConstants.CacheDir, Path.GetFileName(entry.File));

        /// <summary>
        /// Borra de la raíz de la caché los .zip que ya no se usan: las bases de versiones anteriores y
        /// el pack que dejaba JUGAR hasta ADR-064. Solo con la base vigente ya bajada, y solo .zip: la
        /// copia de la base aplicada, el catálogo y los packs viven aparte. Devuelve cuántos borró.
        /// </summary>
        public int CleanStaleCache()
        {
            if (CommunityEntry == null || CommunityNeedsDownload()) return 0;
            var keep = Path.GetFullPath(CachedDatabasePath(CommunityEntry));
            var deleted = 0;
            foreach (var zip in Directory.GetFiles(AppConstants.CacheDir, "*.zip"))
            {
                if (string.Equals(Path.GetFullPath(zip), keep, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(zip); deleted++; } catch { /* en uso: se limpia la próxima */ }
            }
            return deleted;
        }

        /// <summary>True si la base comunidad hay que (re)descargarla (falta o cambió el hash).</summary>
        public bool CommunityNeedsDownload()
        {
            var entry = CommunityEntry;
            if (entry == null) return false;
            var cachedPath = CachedDatabasePath(entry);
            if (!File.Exists(cachedPath)) return true;
            return !Config.CachedDatabases.TryGetValue(CommunityId, out var cached)
                   || !HashUtil.HashesEqual(cached.Sha256, entry.Sha256);
        }

        /// <summary>
        /// Baja la base Comunidad a la caché si falta o cambió, **sin aplicarla**. La pantalla la llama
        /// sola apenas carga el manifest, para que JUGAR no tenga que esperar una descarga
        /// ([ADR-064](../../docs/DECISIONS.md)); pisar el <c>database.xml</c> sigue siendo cosa de
        /// JUGAR, porque con el juego abierto no se toca.
        /// </summary>
        public async Task DownloadCommunityAsync(IProgress<DownloadProgress> progress, CancellationToken ct = default)
        {
            var entry = CommunityEntry;
            if (entry == null || !CommunityNeedsDownload()) return;

            var uri = ManifestService.ResolveFileUri(Config.ManifestUrl, entry.File);
            await _downloadService.DownloadAndVerifyAsync(uri, entry.Sha256, CachedDatabasePath(entry), progress, ct)
                .ConfigureAwait(false);
            Config.CachedDatabases[CommunityId] = new CachedFile { Version = entry.Version, Sha256 = entry.Sha256 };
            _configService.Save(Config);
        }

        private async Task<string> EnsureCommunityDownloadedAsync(
            IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            var entry = CommunityEntry
                ?? throw new InvalidOperationException("El manifest no incluye la base comunidad.");
            var cachedPath = CachedDatabasePath(entry);

            await DownloadCommunityAsync(progress, ct).ConfigureAwait(false);

            // La base puede venir como .zip (con el database.xml adentro) o como .xml crudo.
            // El SHA-256 se verificó sobre lo descargado; si es zip, extraemos el xml para aplicarlo.
            if (cachedPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var xmlPath = Path.Combine(AppConstants.CacheDir, "community.applied.xml");
                ZipUtil.ExtractSingleXml(cachedPath, xmlPath);
                return xmlPath;
            }
            return cachedPath;
        }

        // ---------------- Aplicar base seleccionada ----------------

        public bool HasOriginalBackup() => _databaseService.HasOriginalBackup();

        /// <summary>
        /// True si la base seleccionada todavía no está aplicada (o cambió de versión / falta el
        /// database.xml), de modo que JUGAR deba aplicarla antes de lanzar.
        /// </summary>
        public bool NeedsApply(string baseId)
        {
            var dbXml = InstallationService.DatabaseXmlPath(Config.SunAndMoonPath);
            if (!File.Exists(dbXml)) return true;
            if (!string.Equals(Config.AppliedBaseId, baseId, StringComparison.OrdinalIgnoreCase)) return true;

            if (string.Equals(baseId, CommunityId, StringComparison.OrdinalIgnoreCase))
            {
                var entry = CommunityEntry;
                if (entry != null && !string.Equals(Config.AppliedBaseVersion, entry.Version, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>Aplica la base indicada (descargando comunidad si hace falta) con backups previos.</summary>
        public async Task ApplyBaseAsync(string baseId, IProgress<DownloadProgress> progress, CancellationToken ct = default)
        {
            string sourceXml;
            string version;

            if (string.Equals(baseId, OriginalId, StringComparison.OrdinalIgnoreCase))
            {
                if (!_databaseService.HasOriginalBackup())
                    throw new InvalidOperationException(
                        "No hay backup de la base original. Se captura en el primer arranque sobre una instalación limpia.");
                sourceXml = AppConstants.OriginalBackupPath;
                version = "original";
            }
            else
            {
                sourceXml = await EnsureCommunityDownloadedAsync(progress, ct).ConfigureAwait(false);
                version = CommunityEntry?.Version;
            }

            _databaseService.ApplyDatabase(Config.SunAndMoonPath, sourceXml);
            Config.AppliedBaseId = baseId;
            Config.AppliedBaseVersion = version;
            Config.SelectedBaseId = baseId;
            _configService.Save(Config);
        }

        // ---------------- Pack de imágenes ----------------

        public bool ImagesNeedSync()
        {
            var img = Manifest?.Images;
            if (img == null || string.IsNullOrWhiteSpace(img.File)) return false;
            return !HashUtil.HashesEqual(Config.AppliedImagePackSha256, img.Sha256);
        }

        /// <summary>
        /// Aplica el pack de la sección <c>images</c> del manifest del bucket. **JUGAR ya no lo llama**
        /// ([ADR-064](../../docs/DECISIONS.md)): los packs se bajan a mano desde el listado, este
        /// incluido. Queda porque su registro (<c>appliedImagePackSha256</c>) es el que dejaron las
        /// versiones anteriores, y <see cref="PackIsCurrent"/> lo sigue leyendo.
        /// </summary>
        public async Task SyncImagesAsync(IProgress<DownloadProgress> progress, CancellationToken ct = default)
        {
            var img = Manifest?.Images;
            if (img == null || !ImagesNeedSync()) return;

            var cachedZip = Path.Combine(AppConstants.CacheDir, Path.GetFileName(img.File));
            var uri = ManifestService.ResolveFileUri(Config.ManifestUrl, img.File);
            await _downloadService.DownloadAndVerifyAsync(uri, img.Sha256, cachedZip, progress, ct)
                .ConfigureAwait(false);

            _imagePackService.ApplyImagePack(Config.SunAndMoonPath, cachedZip);

            Config.AppliedImagePackVersion = img.Version;
            Config.AppliedImagePackSha256 = img.Sha256;
            // El mismo archivo está en el pool: se anota ahí también para que el listado no lo
            // muestre como pendiente después de que JUGAR ya lo aplicó.
            var bundled = ImagePacks.FirstOrDefault(IsBundledPack);
            if (bundled != null)
                Config.AppliedImagePacks[bundled.Id] = new CachedFile { Version = img.Version, Sha256 = img.Sha256 };
            _configService.Save(Config);
        }

        // ---------------- Catálogo del Buscador ----------------

        /// <summary>True si el manifest trae catálogo y algún archivo falta o cambió de hash.</summary>
        public bool CatalogNeedsSync()
        {
            var cat = Manifest?.Catalog;
            if (cat == null) return false;
            return CatalogFileNeedsSync("cards", cat.Cards)
                || CatalogFileNeedsSync("rules", cat.Rules)
                || CatalogFileNeedsSync("filters", cat.Filters);
        }

        private bool CatalogFileNeedsSync(string key, CatalogFileEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.File)) return false;
            var path = Path.Combine(AppConstants.CatalogDir, Path.GetFileName(entry.File));
            if (!File.Exists(path)) return true;
            return !Config.CachedCatalogFiles.TryGetValue(key, out var cached)
                   || !HashUtil.HashesEqual(cached.Sha256, entry.Sha256);
        }

        /// <summary>
        /// Descarga (con verificación SHA-256 y confinamiento al origen del manifest, igual que
        /// bases/imágenes) los archivos del catálogo que falten o hayan cambiado, a
        /// cache/catalog/. Devuelve true si descargó algo (la UI invalida el catálogo cargado).
        /// </summary>
        public async Task<bool> SyncCatalogAsync(IProgress<DownloadProgress> progress, CancellationToken ct = default)
        {
            var cat = Manifest?.Catalog;
            if (cat == null) return false;

            var downloaded = false;
            foreach (var pair in new[]
            {
                new KeyValuePair<string, CatalogFileEntry>("cards", cat.Cards),
                new KeyValuePair<string, CatalogFileEntry>("rules", cat.Rules),
                new KeyValuePair<string, CatalogFileEntry>("filters", cat.Filters),
            })
            {
                var entry = pair.Value;
                if (!CatalogFileNeedsSync(pair.Key, entry)) continue;

                var destPath = Path.Combine(AppConstants.CatalogDir, Path.GetFileName(entry.File));
                var uri = ManifestService.ResolveFileUri(Config.ManifestUrl, entry.File);
                await _downloadService.DownloadAndVerifyAsync(uri, entry.Sha256, destPath, progress, ct)
                    .ConfigureAwait(false);

                Config.CachedCatalogFiles[pair.Key] = new CachedFile { Version = entry.Version, Sha256 = entry.Sha256 };
                downloaded = true;
            }
            if (downloaded) _configService.Save(Config);
            return downloaded;
        }

        // ---------------- Packs de imágenes del pool (manifest de la app) ----------------

        private PoolManifest _poolManifest;
        private string _poolManifestUrl;

        /// <summary>
        /// Carga (o recarga) el manifest del pool y, en paralelo, el de transición que está al lado
        /// (<see cref="AppConstants.PoolTransitionManifestFile"/>). El principal es obligatorio: si
        /// falla, tira como siempre. El de transición es opcional: si no existe, no responde o no se
        /// puede leer, se sigue con el principal solo y sin aviso (lo único que trae hoy es la ayuda
        /// de reglas). URL alternativa solo para tests.
        /// </summary>
        public async Task LoadPoolManifestAsync(string url = null, CancellationToken ct = default)
        {
            var mainUrl = url ?? AppConstants.PoolManifestUrl;
            var transition = FetchTransitionManifestAsync(mainUrl, ct);
            var main = await _manifestService.FetchPoolAsync(mainUrl, ct).ConfigureAwait(false);
            var extra = await transition.ConfigureAwait(false);
            _poolManifestUrl = mainUrl;
            _poolManifest = MergePoolManifests(main, extra);
            SeedKnownImagePacks();
        }

        /// <summary>
        /// El manifest de transición, o null si no se pudo. Se resuelve con
        /// <see cref="ManifestService.ResolveFileUri"/> contra el principal: mismo origen y mismo
        /// directorio, y el fetch aplica las mismas reglas de esquema (HTTPS).
        /// </summary>
        private async Task<PoolManifest> FetchTransitionManifestAsync(string mainUrl, CancellationToken ct)
        {
            try
            {
                var uri = ManifestService.ResolveFileUri(mainUrl, AppConstants.PoolTransitionManifestFile);
                return await _manifestService.FetchPoolAsync(uri.AbsoluteUri, ct).ConfigureAwait(false);
            }
            catch
            {
                return null; // sin transición: se sigue sin lo que traiga (la ayuda de reglas)
            }
        }

        /// <summary>
        /// Une el manifest principal del pool con el de transición, con la regla de la app: si un id
        /// está en los dos, manda el principal. Los paquetes del de transición van después, en su
        /// orden. Las URLs de todos se siguen validando contra el origen del principal al bajar
        /// (el de transición está en el mismo directorio, así que es el mismo origen).
        /// </summary>
        public static PoolManifest MergePoolManifests(PoolManifest main, PoolManifest transition)
        {
            var merged = new PoolManifest { Packages = new List<PoolPackage>(main?.Packages ?? new List<PoolPackage>()) };
            if (transition?.Packages == null) return merged;
            var ids = new HashSet<string>(
                merged.Packages.Where(p => p?.Id != null).Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var pkg in transition.Packages)
            {
                if (pkg?.Id == null || ids.Contains(pkg.Id)) continue;
                merged.Packages.Add(pkg);
                ids.Add(pkg.Id);
            }
            return merged;
        }

        /// <summary>
        /// La primera vez que se ve el pool, se anota **todo** lo que hay como ya conocido. Sin esta
        /// siembra, estrenar la versión que trajo <see cref="PackIsNew"/> marcaría los ~20 arcos que
        /// existen desde siempre como novedades, que es justo el ruido que
        /// [ADR-054](../../docs/DECISIONS.md) quiere evitar. Después de la siembra, lo que aparezca
        /// es genuinamente nuevo ([ADR-056](../../docs/DECISIONS.md)).
        /// </summary>
        private void SeedKnownImagePacks()
        {
            if (Config.KnownImagePacks != null) return; // ya sembrado: null ≠ lista vacía
            Config.KnownImagePacks = ImagePacks.Select(p => p.Id).ToList();
            try { _configService.Save(Config); } catch { /* se resiembra en el próximo arranque */ }
        }

        /// <summary>
        /// **Todos** los packs de imágenes del pool, en el orden del manifest. Vacío si no se cargó.
        ///
        /// El pool es la fuente de verdad de qué packs existen: cualquier pack nuevo —de un arco o de
        /// la comunidad— aparece acá solo, por su `type: "images"`, sin tocar nada del launcher. La
        /// lista **incluye** el pack que el manifest del bucket marca como incluido
        /// (<see cref="IsBundledPack"/>): es un pack más, no una categoría aparte
        /// ([ADR-055](../../docs/DECISIONS.md)).
        /// </summary>
        public IReadOnlyList<PoolPackage> ImagePacks =>
            _poolManifest?.Packages?
                .Where(p => string.Equals(p.Type, "images", StringComparison.OrdinalIgnoreCase))
                .ToList() ?? (IReadOnlyList<PoolPackage>)new List<PoolPackage>();

        /// <summary>
        /// El pack que la sección `images` del manifest del bucket señala: el **recomendado**. Hasta
        /// [ADR-064](../../docs/DECISIONS.md) se aplicaba solo al apretar JUGAR; ahora se baja a mano
        /// como los demás, pero avisa aunque esté en su versión inicial (<see cref="PackIsPending"/>).
        /// **También está publicado en el pool**, así que se lo reconoce por
        /// **hash** y no por id: si algún día los contenidos se separan, los hashes dejan de coincidir
        /// y pasa a ser un pack común.
        ///
        /// "Incluido" es una **propiedad de un pack**, no una familia: los packs de la comunidad que
        /// vengan después son packs del pool como cualquier otro ([ADR-055](../../docs/DECISIONS.md)).
        /// </summary>
        public bool IsBundledPack(PoolPackage pack) =>
            Manifest?.Images?.Sha256 != null && pack?.Sha256 != null &&
            HashUtil.HashesEqual(Manifest.Images.Sha256, pack.Sha256);

        /// <summary>
        /// Un pack en su **versión inicial** (1.0) no cuenta como pendiente. Los packs por arco son
        /// contenido de catálogo, no novedades: quien quiera las imágenes de un arco las baja cuando
        /// se le da la gana, y marcar los ~20 arcos como "te falta esto" al arrancar convierte el
        /// aviso en ruido permanente que se aprende a ignorar. Que un pack pase de 1.0 **sí** es una
        /// novedad: significa que se republicó con imágenes nuevas o corregidas.
        ///
        /// Se compara numéricamente ("1", "1.0" y "1.0.0" son lo mismo) para no atarse a cómo lo
        /// escriba quien publica el pool.
        ///
        /// Límite conocido: si un pack se republica **sin** subir la versión, sigue sin contarse. Es
        /// deliberado — la versión es lo único que el pool promete como "esto cambió"— y el pack
        /// igual aparece con "Actualización disponible" al abrir el listado.
        /// </summary>
        public static bool IsInitialPackVersion(string version) =>
            VersionUtil.Compare(version, "1.0") == 0;

        /// <summary>
        /// True si el pack **apareció después** de que este launcher viera el pool por primera vez.
        /// Con la sola regla de la versión inicial, una expa nueva de la comunidad —que sale en 1.0—
        /// no se avisaba nunca: "pack que nunca vimos" y "pack viejo que nunca bajaste" son cosas
        /// distintas y esto las separa ([ADR-056](../../docs/DECISIONS.md)).
        /// </summary>
        public bool PackIsNew(PoolPackage pack) =>
            pack != null && Config.KnownImagePacks != null &&
            !Config.KnownImagePacks.Contains(pack.Id, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True si el pack merece aparecer como pendiente en la pantalla del launcher: no lo tenemos
        /// aplicado en la versión publicada **y** además es algo que vale la pena avisar — o sea, o
        /// se republicó (versión distinta de la inicial), es un pack nuevo que antes no estaba, o es el
        /// recomendado: desde que JUGAR dejó de aplicarlo ([ADR-064](../../docs/DECISIONS.md)), el aviso
        /// es lo único que le dice a quien no lo tiene que le falta.
        /// </summary>
        public bool PackIsPending(PoolPackage pack) =>
            pack != null && !PackIsCurrent(pack) &&
            (!IsInitialPackVersion(pack.Version) || PackIsNew(pack) || IsBundledPack(pack));

        /// <summary>
        /// True si el pack ya está aplicado en esta versión exacta (por hash).
        ///
        /// El pack incluido se aplica por **dos** caminos —JUGAR y el listado— y cada uno dejaba su
        /// registro: `appliedImagePackSha256` uno, `appliedImagePacks[id]` el otro. Se consultan los
        /// dos (y al aplicar se escriben los dos, ver <see cref="ApplyPoolImagePackAsync"/> y
        /// <see cref="SyncImagesAsync"/>): así el mismo archivo no queda "al día" por un lado y
        /// "actualización disponible" por el otro, que era el problema de fondo de
        /// [ADR-048](../../docs/DECISIONS.md).
        /// </summary>
        public bool PackIsCurrent(PoolPackage pack)
        {
            if (pack == null) return false;
            if (Config.AppliedImagePacks.TryGetValue(pack.Id, out var cached)
                && HashUtil.HashesEqual(cached.Sha256, pack.Sha256)) return true;
            return IsBundledPack(pack) && HashUtil.HashesEqual(Config.AppliedImagePackSha256, pack.Sha256);
        }

        public bool PackWasApplied(PoolPackage pack) =>
            pack != null &&
            (Config.AppliedImagePacks.ContainsKey(pack.Id) ||
             (IsBundledPack(pack) && !string.IsNullOrEmpty(Config.AppliedImagePackSha256)));

        /// <summary>
        /// Descarga un pack del pool (URL validada contra el origen del manifest, SHA-256
        /// verificado), lo extrae sobre &lt;SunAndMoon&gt;\images\ con la protección zip-slip de
        /// ImagePackService, borra el zip (pesan hasta ~280MB) y registra la versión aplicada.
        /// </summary>
        public async Task ApplyPoolImagePackAsync(PoolPackage pack, IProgress<DownloadProgress> progress, CancellationToken ct = default)
        {
            if (!InstallationService.IsValidInstall(Config.SunAndMoonPath))
                throw new InvalidOperationException("No hay una instalación válida de Sun and Moon configurada.");
            if (_poolManifestUrl == null)
                throw new InvalidOperationException("El manifest del pool no está cargado.");

            var uri = ManifestService.ResolveSameOriginUrl(_poolManifestUrl, pack.Url);
            var zipPath = PackZipPath(pack.Id, pack.Version)
                ?? throw new InvalidOperationException("El manifest del pool trae un pack con un nombre o una versión inválidos.");

            await _downloadService.DownloadAndVerifyAsync(uri, pack.Sha256, zipPath, progress, ct)
                .ConfigureAwait(false);
            try
            {
                _imagePackService.ApplyImagePack(Config.SunAndMoonPath, zipPath);
            }
            finally
            {
                try { File.Delete(zipPath); } catch { /* limpieza best-effort */ }
            }

            Config.AppliedImagePacks[pack.Id] = new CachedFile { Version = pack.Version, Sha256 = pack.Sha256 };
            // Bajado deja de ser novedad aunque después cambie de versión: ahí manda la regla de la
            // versión, como cualquier otro pack.
            if (Config.KnownImagePacks != null && !Config.KnownImagePacks.Contains(pack.Id, StringComparer.OrdinalIgnoreCase))
                Config.KnownImagePacks.Add(pack.Id);
            if (IsBundledPack(pack))
            {
                // Mismo archivo que aplica JUGAR: se anota también en su registro, o el próximo
                // arranque lo volvería a bajar por el otro camino.
                Config.AppliedImagePackVersion = pack.Version;
                Config.AppliedImagePackSha256 = pack.Sha256;
            }
            _configService.Save(Config);
        }

        // ---------------- Resumen de pendientes ----------------

        /// <summary>
        /// Lo que el usuario tiene por hacer, en una sola pasada. Existe para que la pantalla del
        /// launcher pueda decir **"todo al día"** con fundamento: antes cada cosa informaba su propio
        /// estado por separado —y los packs, solo adentro del modal—, así que "no veo nada rojo" no
        /// significaba que no hubiera nada pendiente.
        ///
        /// No entra el catálogo del Buscador: se sincroniza solo al refrescar y no hay ninguna acción
        /// que el usuario pueda tomar al respecto.
        /// </summary>
        public sealed class PendingSummary
        {
            /// <summary>Hay una versión más nueva del launcher (tiene su propio banner).</summary>
            public bool LauncherUpdate { get; set; }
            /// <summary>La base Comunidad publicada no es la que está descargada.</summary>
            public bool CommunityBase { get; set; }
            /// <summary>
            /// Packs de imágenes pendientes, sin contar los que están en su versión inicial. Es un
            /// solo número para **todos**: no hay una categoría "packs de la comunidad" aparte
            /// ([ADR-055](../../docs/DECISIONS.md)).
            /// </summary>
            public int ImagePacks { get; set; }

            /// <summary>Sin contar el update del launcher, que se avisa aparte y en grande.</summary>
            public bool AnyData => CommunityBase || ImagePacks > 0;
            public bool Any => AnyData || LauncherUpdate;
        }

        /// <summary>
        /// True si el manifest del pool se pudo cargar. Sin él no hay lista de packs, y "0 packs
        /// pendientes" y "no sé si hay packs pendientes" no son lo mismo para el usuario.
        /// </summary>
        public bool PoolManifestLoaded => _poolManifest != null;

        public PendingSummary GetPendingSummary() => new PendingSummary
        {
            LauncherUpdate = LauncherUpdateAvailable(),
            CommunityBase = CommunityNeedsDownload(),
            // Con el pool cargado la lista ya incluye el pack incluido, y se cuenta como cualquier
            // otro. Sin pool no hay lista, pero el manifest del bucket alcanza para saber de ese uno.
            ImagePacks = PoolManifestLoaded
                ? ImagePacks.Count(PackIsPending)
                : (ImagesNeedSync() ? 1 : 0),
        };

        // ---------------- Catálogo del Buscador desde el pool ----------------

        // Mapeo package del pool → clave de config y nombre base local. El nombre local lleva
        // la versión (cards_db-2.3.1.zip) porque CatalogStore elige la versión más alta por
        // nombre de archivo; la URL del pool termina sin versión (cards_db.zip).
        // La ayuda de reglas (tipo "ayuda", del manifest de transición) va última y es opcional: si
        // su descarga falla, el resto del catálogo queda igual (ver SyncCatalogFromPoolAsync).
        private const string RulesHelpKey = "ayuda";

        private static readonly Tuple<string, string, string>[] CatalogPoolParts =
        {
            Tuple.Create("cards", "database", "cards_db"),
            Tuple.Create("rules", "rules", "rules"),
            Tuple.Create("filters", "filters", "filters"),
            Tuple.Create(RulesHelpKey, "ayuda", "ayuda_reglas"),
        };

        private PoolPackage FindPoolPackage(string type) =>
            _poolManifest?.Packages?.FirstOrDefault(p =>
                string.Equals(p.Type, type, StringComparison.OrdinalIgnoreCase));

        /// <summary>True si el pool (ya cargado) trae catálogo con algo para (re)descargar.</summary>
        public bool CatalogNeedsSyncFromPool()
        {
            if (_poolManifest == null) return false;
            foreach (var part in CatalogPoolParts)
            {
                var pkg = FindPoolPackage(part.Item2);
                if (pkg != null && CatalogPoolFileNeedsSync(part.Item1, part.Item3, pkg)) return true;
            }
            return false;
        }

        private bool CatalogPoolFileNeedsSync(string key, string baseName, PoolPackage pkg)
        {
            var path = CatalogLocalPath(baseName, pkg.Version, pkg.Url);
            if (path == null) return false; // versión inutilizable: ese archivo se saltea
            if (!File.Exists(path)) return true;
            return !Config.CachedCatalogFiles.TryGetValue(key, out var cached)
                   || !HashUtil.HashesEqual(cached.Sha256, pkg.Sha256);
        }

        private static readonly Regex SafeCatalogVersion = new Regex(@"^[0-9A-Za-z._-]+\z");
        private static readonly Regex SafeCatalogExtension = new Regex(@"^\.[0-9A-Za-z]+\z");

        /// <summary>
        /// Ruta de <c>cache/catalog/</c> para un archivo del pool, o null si no se puede armar una
        /// segura. La versión y la extensión salen del manifest: sin validarlas, un <c>..\</c> en la
        /// versión escribiría fuera de la carpeta. Pública por el SelfTest.
        /// </summary>
        public static string CatalogLocalPath(string baseName, string version, string url)
        {
            if (version == null || !SafeCatalogVersion.IsMatch(version) || version.Contains("..")) return null;

            // Una URL inválida no tira acá: la rechaza ResolveSameOriginUrl al bajar.
            var ext = Uri.TryCreate(url, UriKind.Absolute, out var u) ? Path.GetExtension(u.AbsolutePath) : null;
            if (string.IsNullOrEmpty(ext)) ext = ".json";
            if (!SafeCatalogExtension.IsMatch(ext)) return null;

            return PathInside(AppConstants.CatalogDir, baseName + "-" + version + ext);
        }

        /// <summary>
        /// Dónde se baja el zip de un pack antes de extraerlo, o null si el id o la versión, que salen
        /// del manifest, no sirven como nombre de archivo. Pública por el SelfTest.
        /// </summary>
        public static string PackZipPath(string id, string version)
        {
            if (new[] { id, version }.Any(s => s == null || !SafeCatalogVersion.IsMatch(s) || s.Contains(".."))) return null;
            return PathInside(Path.Combine(AppConstants.CacheDir, "packs"), id + "-" + version + ".zip");
        }

        /// <summary>La ruta completa de un archivo de esa carpeta, o null si quedaría afuera.</summary>
        private static string PathInside(string dir, string fileName)
        {
            var root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, fileName));
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
        }

        /// <summary>
        /// Sincroniza cards_db/rules/filters (y la ayuda de reglas, si el pool la trae) desde el pool
        /// a cache/catalog/ (URL same-origin + SHA-256, como los packs). Borra las versiones viejas de cada archivo para que la
        /// caché no acumule. Devuelve true si descargó algo.
        /// </summary>
        public async Task<bool> SyncCatalogFromPoolAsync(IProgress<DownloadProgress> progress, CancellationToken ct = default)
        {
            if (_poolManifest == null) return false;

            var downloaded = false;
            foreach (var part in CatalogPoolParts)
            {
                var pkg = FindPoolPackage(part.Item2);
                if (pkg == null || !CatalogPoolFileNeedsSync(part.Item1, part.Item3, pkg)) continue;

                // no es null: CatalogPoolFileNeedsSync ya salteó las versiones inutilizables
                var destPath = CatalogLocalPath(part.Item3, pkg.Version, pkg.Url);
                var localName = Path.GetFileName(destPath);
                try
                {
                    var uri = ManifestService.ResolveSameOriginUrl(_poolManifestUrl, pkg.Url);
                    await _downloadService.DownloadAndVerifyAsync(uri, pkg.Sha256, destPath, progress, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception) when (part.Item1 == RulesHelpKey && !ct.IsCancellationRequested)
                {
                    // Ayuda de reglas: opcional. Origen, hash o red que fallen → se sigue sin ella
                    // (o con la anterior en caché) y sin error visible; el próximo chequeo reintenta.
                    continue;
                }

                CleanupOldCatalogVersions(part.Item3, localName);
                Config.CachedCatalogFiles[part.Item1] = new CachedFile { Version = pkg.Version, Sha256 = pkg.Sha256 };
                downloaded = true;
            }
            if (downloaded) _configService.Save(Config);
            return downloaded;
        }

        private static void CleanupOldCatalogVersions(string baseName, string keepFileName)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(AppConstants.CatalogDir, baseName + "-*"))
                    if (!string.Equals(Path.GetFileName(file), keepFileName, StringComparison.OrdinalIgnoreCase))
                        File.Delete(file);
            }
            catch
            {
                // limpieza best-effort: una versión vieja no molesta (se elige la más alta)
            }
        }

        // ---------------- Lanzar ----------------

        public void Play() => _gameLauncher.Launch(Config.SunAndMoonPath);
    }
}
