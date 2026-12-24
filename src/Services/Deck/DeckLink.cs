using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using L5ArgentinaLauncher.Models;

namespace L5ArgentinaLauncher.Services.Deck
{
    /// <summary>Un mazo o una lista que mandó otra persona, todavía sin guardar.</summary>
    public class SharedDeck
    {
        public bool IsList { get; set; }
        public string Name { get; set; }
        public string Text { get; set; }
    }

    /// <summary>
    /// El link que abre un mazo o una lista en el buscador de la web. El mazo viaja entero adentro:
    /// no se sube nada. El formato es un contrato con la web y la app (Gunso,
    /// <c>especificaciones/mazo-y-lista-web.md</c>).
    /// </summary>
    public static class DeckLink
    {
        private const string WebSearch = "https://l5argentina.com.ar/cartas/";

        /// <summary>null si no tiene ninguna carta con copias.</summary>
        public static string For(DeckRepository repo, string deckId)
        {
            var deck = repo.GetDeckById(deckId);
            var cards = repo.GetCardsWithCards(deckId)
                .Where(x => x.Entry.Quantity > 0)
                .OrderBy(x => DeckRepository.ExportGroupIndex(x.Card.DeckGroup))
                .ThenBy(x => x.Card.Type, StringComparer.Ordinal)
                .ThenBy(x => x.Card.Name, StringComparer.Ordinal)
                .Select(x => x.Card)
                .ToList();
            if (deck == null || cards.Count == 0) return null;

            // La carta de la vista previa del chat: el stronghold si hay uno, si no la primera
            var cover = cards.FirstOrDefault(c => c.Type == "stronghold") ?? cards[0];
            return WebSearch + (deck.Type == "list" ? "?lista=" : "?mazo=") +
                   Payload(repo.LinkText(deckId)) + "&c=" + Uri.EscapeDataString(cover.Id);
        }

        // ---------------------------------------------------------------- leer uno recibido

        private const int MaxPayload = 8000;      // el tope de la web (lista.js)
        private const int MaxText = 64 * 1024;    // un mazo pesa ~1 KB: más que esto no es un mazo

        private static readonly Regex UrlRe = new Regex(
            @"https?://(?:www\.)?l5argentina\.com\.ar/cartas/?[?#]\S*", RegexOptions.IgnoreCase);
        private static readonly Regex PayloadRe = new Regex(@"[?&#](mazo|lista)=([A-Za-z0-9_-]+)");
        private static readonly Regex HeaderRe = new Regex(@"^#\s*(.*?)\s*-\s*\((\d+)\)\s*\[\d+\]$");
        private static readonly Regex LineRe = new Regex(@"^(\d+)\s+(.+)$");

        /// <summary>
        /// true si el texto es (o trae, como un mensaje de chat) un link del buscador de la web.
        /// <paramref name="shared"/> queda en null si ese link no trae un mazo o está cortado.
        /// Un link adentro de una nota ("# …") de un txt no cuenta: ese texto es el mazo.
        /// </summary>
        public static bool TryRead(string text, out SharedDeck shared)
        {
            shared = null;
            var url = Lines(text).Where(l => !l.StartsWith("#")).Select(l => UrlRe.Match(l)).FirstOrDefault(m => m.Success);
            if (url == null) return false;

            var payload = PayloadRe.Match(url.Value);
            if (!payload.Success) return true;
            var inflated = Inflate(payload.Groups[2].Value);
            if (inflated == null) return true;

            // DeflateStream no avisa si faltan datos: devuelve lo que pudo leer. La cabecera dice
            // cuántas cartas tiene que haber; si hay menos, el link llegó cortado.
            var header = Lines(inflated).Select(l => HeaderRe.Match(l)).FirstOrDefault(m => m.Success);
            int expected;
            if (header == null || !int.TryParse(header.Groups[2].Value, out expected)) return true;
            if (CardLines(inflated).Sum(l => (long)l.Quantity) < expected) return true;

            shared = FromText(inflated, payload.Groups[1].Value == "lista");
            return true;
        }

        /// <summary>Un txt pegado, como mazo o lista sin guardar.</summary>
        public static SharedDeck FromText(string text, bool isList = false)
        {
            var name = Lines(text).Select(l => HeaderRe.Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value ?? "";
            return new SharedDeck { IsList = isList, Text = text, Name = name.Length > 80 ? name.Substring(0, 80) : name };
        }

        /// <summary>
        /// Suma lo recibido a un mazo o lista, vacío o no. Un mazo pasa por las reglas de siempre
        /// (<see cref="DeckRepository.ImportCards"/>); una lista toma todo lo que exista, porque es
        /// material para mirar y no un mazo legal (ADR-045).
        /// </summary>
        public static ImportResult Fill(DeckRepository repo, string deckId, SharedDeck shared)
        {
            var isList = repo.GetDeckById(deckId).Type == DeckLibrary.ListType;
            var lines = SunAndMoonDeckFile.NormalizeForImport(shared.Text).Split('\n').Select(l => l.Trim()).ToList();
            var result = new ImportResult();
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].Length == 0 || lines[i].StartsWith("#")) continue;
                var m = LineRe.Match(lines[i]);
                var name = m.Success ? m.Groups[2].Value : lines[i];
                var card = repo.GetCardByNameRelaxed(name);
                if (isList)
                {
                    if (card == null) { result.NotFound++; result.NotFoundNames.Add(name); }
                    else if (repo.GetDeckCard(deckId, card.Id) == null)
                    {
                        repo.SetInList(deckId, card.Id, true);
                        result.Imported++;
                    }
                    lines[i] = "";
                }
                else if (card != null) lines[i] = (m.Success ? m.Groups[1].Value + " " : "") + card.Name;
            }
            var rest = repo.ImportCards(deckId, string.Join("\n", lines)); // en una lista quedan solo las notas
            if (isList) return result;
            // ImportCards recorta al tope en silencio (paridad con la app): acá se cuenta para avisar
            rest.OverLimit = CardLines(string.Join("\n", lines))
                .Where(l => !rest.NotFoundNames.Contains(l.Name)).Sum(l => l.Quantity) - rest.Imported;
            return rest;
        }

        private static System.Collections.Generic.IEnumerable<string> Lines(string text) =>
            (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);

        private static System.Collections.Generic.IEnumerable<(int Quantity, string Name)> CardLines(string text)
        {
            foreach (var line in Lines(SunAndMoonDeckFile.NormalizeForImport(text)).Where(l => !l.StartsWith("#")))
            {
                var m = LineRe.Match(line);
                int quantity;
                if (m.Success && int.TryParse(m.Groups[1].Value, out quantity)) yield return (quantity, m.Groups[2].Value);
                else yield return (1, line);
            }
        }

        /// <summary>null si no es un payload válido o si descomprimido es demasiado grande.</summary>
        private static string Inflate(string payload)
        {
            if (payload.Length > MaxPayload || payload.Length % 4 == 1) return null;
            try
            {
                var bytes = Convert.FromBase64String(payload.Replace('-', '+').Replace('_', '/')
                    .PadRight((payload.Length + 3) / 4 * 4, '='));
                using (var deflate = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress))
                using (var reader = new StreamReader(deflate, Encoding.UTF8))
                {
                    var buffer = new char[MaxText + 1];
                    var length = reader.ReadBlock(buffer, 0, buffer.Length);
                    return length > MaxText ? null : new string(buffer, 0, length);
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is InvalidDataException) { return null; }
        }

        /// <summary>base64url sin padding de deflate crudo (RFC 1951) del texto en UTF-8.</summary>
        private static string Payload(string text)
        {
            using (var output = new MemoryStream())
            {
                using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
                {
                    var bytes = Encoding.UTF8.GetBytes(text);
                    deflate.Write(bytes, 0, bytes.Length);
                }
                return Convert.ToBase64String(output.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            }
        }
    }
}
