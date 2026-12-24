using System;
using System.IO;
using System.Text.Json;
using L5ArgentinaLauncher.Models;

namespace L5ArgentinaLauncher.Services
{
    /// <summary>Carga/guarda la config del usuario en %APPDATA% (spec §13).</summary>
    public class ConfigService
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            WriteIndented = true,
        };

        public UserConfig Load()
        {
            UserConfig config = null;
            try
            {
                if (File.Exists(AppConstants.ConfigPath))
                {
                    var json = File.ReadAllText(AppConstants.ConfigPath);
                    config = JsonSerializer.Deserialize<UserConfig>(json, JsonOpts);
                }
            }
            catch
            {
                // Config corrupta: arrancamos con una nueva en vez de morir.
                config = null;
            }

            config = config ?? new UserConfig();

            config.ManifestUrl = CurrentManifestUrl(config.ManifestUrl);

            if (config.CachedDatabases == null)
                config.CachedDatabases = new System.Collections.Generic.Dictionary<string, CachedFile>();

            return config;
        }

        /// <summary>
        /// La URL del manifest a usar: el default si no hay ninguna o si quedó guardado el default
        /// anterior (r2.dev, ADR-071). La que puso el usuario no se toca.
        /// </summary>
        internal static string CurrentManifestUrl(string saved)
        {
            const string legacyDefault = AppConstants.LegacyCdnBase + "sunandmoon/manifest.json";
            return string.IsNullOrWhiteSpace(saved)
                || string.Equals(saved.Trim(), legacyDefault, StringComparison.OrdinalIgnoreCase)
                ? AppConstants.DefaultManifestUrl
                : saved;
        }

        // Las descargas en segundo plano guardan desde otro hilo mientras la UI guarda desde el suyo
        // (ADR-064): sin el lock, dos Save a la vez se pisan el mismo .tmp.
        private static readonly object SaveLock = new object();

        public void Save(UserConfig config)
        {
            lock (SaveLock)
            {
                Directory.CreateDirectory(AppConstants.AppDataDir);
                var json = JsonSerializer.Serialize(config, JsonOpts);
                // Escritura atómica: a temporal y luego replace, para no dejar config a medias.
                var tmp = AppConstants.ConfigPath + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(AppConstants.ConfigPath))
                    File.Replace(tmp, AppConstants.ConfigPath, null);
                else
                    File.Move(tmp, AppConstants.ConfigPath);
            }
        }
    }
}
