using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace L5ArgentinaLauncher.Services.Deck
{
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
