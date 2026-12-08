using System.Net;
using HtmlAgilityPack;

namespace FluentGit.Core;

internal static class ReleaseNotes
{
    internal static string ToPlainText(string notes, bool html)
    {
        if (string.IsNullOrWhiteSpace(notes)) return "";
        try
        {
            if (!html) return Markdig.Markdown.ToPlainText(notes).Trim();

            var document = new HtmlDocument { OptionMaxNestedChildNodes = 128 };
            document.LoadHtml(notes);
            var root = document.DocumentNode;
            foreach (var hidden in root.SelectNodes("//script|//style|//template") ?? Enumerable.Empty<HtmlNode>())
                hidden.Remove();
            foreach (var block in root.SelectNodes("//p|//li|//div|//pre|//br|//h1|//h2|//h3|//h4|//h5|//h6") ?? Enumerable.Empty<HtmlNode>())
            {
                if (block.Name == "li") block.PrependChild(document.CreateTextNode("• "));
                block.ParentNode?.InsertAfter(document.CreateTextNode("\n"), block);
            }
            return WebUtility.HtmlDecode(root.InnerText).Trim();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Release notes are optional. The dialog still offers the release link and verified installer.
            return "";
        }
    }
}
