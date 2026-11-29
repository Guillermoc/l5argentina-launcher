using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace L5ArgentinaLauncher.Services.Search
{
    /// <summary>
    /// Ayuda de reglas por carta: el <c>ayuda_reglas-X.Y.Z.json</c> que publica Tools (tipo
    /// <c>ayuda</c>, manifest de transición del pool). El cálculo ya viene hecho: acá solo se lee,
    /// se busca por id de carta y se arman los bloques. Contrato:
    /// <c>gunso/especificaciones/ayuda-reglas.md</c> §1.
    ///
    /// Nunca tira hacia la UI: un archivo roto, con <c>schema</c> desconocido o que falta da
    /// <c>null</c>, y una cita o un bloque inválidos se saltean.
    /// </summary>
    public sealed class RulesHelp
    {
        /// <summary>Versión del formato que entiende el launcher. Uno mayor → sin ayuda.</summary>
        public const int SupportedSchema = 1;

        private readonly Dictionary<string, CardEntry> _cards;
        private readonly List<BlockEntry> _blocks;
        private readonly Dictionary<string, SectionEntry> _sections;
        private readonly Dictionary<string, SourceEntry> _sources;

        public string Built { get; }
        public int CardCount => _cards.Count;

        private RulesHelp(FileModel m)
        {
            Built = m.Built;
            _cards = new Dictionary<string, CardEntry>(m.Cards ?? new Dictionary<string, CardEntry>(), StringComparer.Ordinal);
            _blocks = m.Blocks ?? new List<BlockEntry>();
            _sections = m.Sections ?? new Dictionary<string, SectionEntry>();
            _sources = m.Sources ?? new Dictionary<string, SourceEntry>();
        }

        /// <summary>Parsea el archivo. Null si no es JSON válido, si falta <c>schema</c> o si es mayor que el soportado.</summary>
        public static RulesHelp Parse(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json)) return null;
                var m = JsonSerializer.Deserialize<FileModel>(json);
                if (m == null || m.Schema < 1 || m.Schema > SupportedSchema) return null;
                return new RulesHelp(m);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Lee y parsea un archivo local. Null si la ruta es null, no existe o falla.</summary>
        public static RulesHelp TryLoadFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                return Parse(File.ReadAllText(path));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Los bloques de una carta, en el orden del archivo, ya resueltos. Vacío si la carta no
        /// figura. Las citas cuya sección o reglamento no está se saltean, y un bloque que se queda
        /// sin citas también. Las keywords de identidad (<c>t</c>) van con el último bloque.
        /// </summary>
        public IReadOnlyList<HelpBlock> ForCard(string cardId)
        {
            var result = new List<HelpBlock>();
            try
            {
                if (string.IsNullOrEmpty(cardId) || !_cards.TryGetValue(cardId, out var entry) || entry?.B == null)
                    return result;

                for (int i = 0; i < entry.B.Count; i++)
                {
                    var idx = entry.B[i];
                    if (idx < 0 || idx >= _blocks.Count || _blocks[idx] == null) continue;
                    var block = _blocks[idx];
                    var cites = new List<HelpCite>();
                    foreach (var cite in block.Cite ?? new List<string>())
                    {
                        var resolved = ResolveCite(cite);
                        if (resolved != null) cites.Add(resolved);
                    }
                    if (cites.Count == 0) continue;
                    var isLast = i == entry.B.Count - 1;
                    result.Add(new HelpBlock(
                        block.Label ?? "",
                        string.IsNullOrWhiteSpace(block.Note) ? null : block.Note,
                        cites,
                        isLast && entry.T != null
                            ? entry.T.Where(s => !string.IsNullOrWhiteSpace(s)).ToList()
                            : new List<string>()));
                }
            }
            catch
            {
                result.Clear();
            }
            return result;
        }

        private HelpCite ResolveCite(string cite)
        {
            if (string.IsNullOrEmpty(cite)) return null;
            var colon = cite.IndexOf(':');
            if (colon <= 0 || colon == cite.Length - 1) return null;
            var srcKey = cite.Substring(0, colon);
            var anchor = cite.Substring(colon + 1);
            if (!_sections.TryGetValue(cite, out var section) || section == null) return null;
            if (!_sources.TryGetValue(srcKey, out var source) || source == null) return null;
            return new HelpCite(
                srcKey.ToUpperInvariant(),
                source.Name ?? srcKey,
                section.Title ?? anchor,
                section.Text ?? "",
                BuildRuleUrl(source.Path, anchor));
        }

        // ------------------------------------------------------------------ link al reglamento

        // Ruta del sitio: solo caracteres de ruta "inofensivos". Nada de ?, #, \, %, espacios ni
        // esquemas: con eso y el host fijo, la URL no puede salir de l5argentina.com.ar.
        private static readonly Regex SafePath = new Regex(@"^/[A-Za-z0-9._~/-]*$");

        /// <summary>
        /// <c>https://l5argentina.com.ar</c> + <paramref name="sourcePath"/> + <c>#</c> + ancla, o
        /// null si el resultado no queda en ese host con https. El host es constante
        /// (<see cref="AppConstants.RulesSiteBaseUrl"/>): del archivo salen solo la ruta y el ancla.
        /// </summary>
        public static string BuildRuleUrl(string sourcePath, string anchor)
        {
            try
            {
                if (string.IsNullOrEmpty(sourcePath) || string.IsNullOrEmpty(anchor)) return null;
                if (!SafePath.IsMatch(sourcePath) || sourcePath.StartsWith("//", StringComparison.Ordinal)) return null;
                var raw = AppConstants.RulesSiteBaseUrl + sourcePath + "#" + Uri.EscapeDataString(anchor);
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
                var site = new Uri(AppConstants.RulesSiteBaseUrl);
                if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
                if (!string.Equals(uri.Host, site.Host, StringComparison.OrdinalIgnoreCase)) return null;
                if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)) return null;
                return uri.AbsoluteUri;
            }
            catch
            {
                return null;
            }
        }

        // ------------------------------------------------------------------ modelo del archivo

        private sealed class FileModel
        {
            [JsonPropertyName("schema")] public int Schema { get; set; }
            [JsonPropertyName("built")] public string Built { get; set; }
            [JsonPropertyName("sources")] public Dictionary<string, SourceEntry> Sources { get; set; }
            [JsonPropertyName("sections")] public Dictionary<string, SectionEntry> Sections { get; set; }
            [JsonPropertyName("blocks")] public List<BlockEntry> Blocks { get; set; }
            [JsonPropertyName("cards")] public Dictionary<string, CardEntry> Cards { get; set; }
        }

        private sealed class SourceEntry
        {
            [JsonPropertyName("name")] public string Name { get; set; }
            [JsonPropertyName("path")] public string Path { get; set; }
        }

        private sealed class SectionEntry
        {
            [JsonPropertyName("title")] public string Title { get; set; }
            [JsonPropertyName("text")] public string Text { get; set; }
        }

        private sealed class BlockEntry
        {
            [JsonPropertyName("label")] public string Label { get; set; }
            [JsonPropertyName("note")] public string Note { get; set; }
            [JsonPropertyName("cite")] public List<string> Cite { get; set; }
        }

        private sealed class CardEntry
        {
            [JsonPropertyName("b")] public List<int> B { get; set; }
            [JsonPropertyName("t")] public List<string> T { get; set; }
        }
    }

    /// <summary>Un bloque de la ayuda de una carta, ya resuelto.</summary>
    public sealed class HelpBlock
    {
        public string Label { get; }
        /// <summary>Null si el bloque no tiene nota.</summary>
        public string Note { get; }
        public IReadOnlyList<HelpCite> Cites { get; }
        /// <summary>Keywords de identidad de la carta; solo en el último bloque (el de identidad).</summary>
        public IReadOnlyList<string> Terms { get; }

        public HelpBlock(string label, string note, IReadOnlyList<HelpCite> cites, IReadOnlyList<string> terms)
        {
            Label = label; Note = note; Cites = cites; Terms = terms;
        }
    }

    /// <summary>Una cita: reglamento, título, extracto y link al sitio (null si no se pudo armar).</summary>
    public sealed class HelpCite
    {
        /// <summary>Etiqueta corta del reglamento: SX, FAQ, 20F.</summary>
        public string SourceTag { get; }
        public string SourceName { get; }
        public string Title { get; }
        /// <summary>Texto plano, párrafos separados por <c>\n\n</c>.</summary>
        public string Text { get; }
        public string Url { get; }

        public HelpCite(string sourceTag, string sourceName, string title, string text, string url)
        {
            SourceTag = sourceTag; SourceName = sourceName; Title = title; Text = text; Url = url;
        }

        public IEnumerable<string> Paragraphs =>
            (Text ?? "").Replace("\r\n", "\n")
                .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => p.Length > 0);
    }
}
