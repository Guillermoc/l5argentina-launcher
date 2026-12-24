using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;

namespace L5ArgentinaLauncher.Views
{
    /// <summary>
    /// Texto de solo lectura que se puede seleccionar y copiar, con el aspecto de un TextBlock
    /// (gunso:T-64). Es un RichTextBox y no un TextBox para conservar las negritas del texto de carta.
    /// </summary>
    public class SelectableText : RichTextBox
    {
        // El contenido va en un Border y no en un ScrollViewer: con ScrollViewer propio, la rueda del
        // mouse sobre el texto no llegaría al panel que lo contiene. El margen negativo compensa los
        // 5 px que el RichTextBox le impone al documento a cada lado (pisa cualquier PagePadding).
        private static readonly ControlTemplate PlainTemplate = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
            "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='RichTextBox'>" +
            "<Border x:Name='PART_ContentHost' Background='Transparent' Margin='-5,0' /></ControlTemplate>");

        public SelectableText()
        {
            Template = PlainTemplate;
            IsReadOnly = true;
            IsUndoEnabled = false;
            IsTabStop = false;
            FocusVisualStyle = null;
            BorderThickness = new Thickness(0);
            Padding = new Thickness(0);
        }

        public void SetText(string text) => SetInlines(new[] { new Run(text ?? "") });

        public void SetInlines(IEnumerable<Inline> inlines)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0), TextAlignment = TextAlignment.Left };
            paragraph.Inlines.AddRange(inlines);
            Document = new FlowDocument(paragraph);
        }
    }
}
