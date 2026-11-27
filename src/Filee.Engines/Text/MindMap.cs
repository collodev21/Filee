// Mind maps (XMind .xmind, FreeMind / Freeplane .mm) → a Markdown outline, in-process (issues #1004, #1543).
// A mind map is a tree of topics, so it reads as an outline: the root topic is the heading, every other topic a bullet
// nested under its parent, a topic's note a quotation under it, a web link a Markdown link. Filee doesn't lay a map out
// or draw it; from Markdown the usual routes reach HTML, TXT, DOCX, PDF and the rest. Layout, colours, icons, images,
// labels, relationships, boundaries and summaries are left out.
// An .xmind file is a ZIP with the map in content.json (XMind 8 "Zen" and later) or content.xml (older versions); .mm is
// one XML file. Both are read with bounded sizes and depth, and XML never loads a DTD or an external entity.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Engines.Text;

/// <summary>One topic of a mind map: its text, its link and note, and the topics under it.</summary>
internal sealed record MindTopic(string Text, string? Link, string? Note, List<MindTopic> Children);

/// <summary>One map (an XMind sheet, a FreeMind file): an optional title and its root topics.</summary>
internal sealed record MindSheet(string? Title, List<MindTopic> Roots);

/// <summary>Reads XMind and FreeMind / Freeplane files into topics and writes them as Markdown.</summary>
internal static class MindMap
{
    /// <summary>The largest XML or JSON part read, in bytes. A real map is far smaller; a ZIP bomb is not read.</summary>
    internal const long MaxBytes = 64L * 1024 * 1024;

    /// <summary>The most topics one file may hold.</summary>
    internal const int MaxTopics = 200_000;

    /// <summary>The deepest nesting of topics.</summary>
    internal const int MaxDepth = 200;

    // ---- XMind ------------------------------------------------------------------------------------------------

    internal static List<MindSheet> ReadXMind(string path, CancellationToken cancellationToken)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new InvalidDataException("The file is not an XMind package (it is not a ZIP archive)."); }
        using (zip)
        {
            var encrypted = HasXMindEncryption(zip);
            var count = 0;
            if (FindEntry(zip, "content.json") is { } json)
            {
                if (encrypted)
                    throw new InvalidDataException("The XMind file is password-protected and cannot be read.");
                return ReadXMindJson(ReadBounded(json), ref count, cancellationToken);
            }
            if (FindEntry(zip, "content.xml") is { } xml)
            {
                if (encrypted)
                    throw new InvalidDataException("The XMind file is password-protected and cannot be read.");
                return ReadXMindXml(ReadBounded(xml), ref count, cancellationToken);
            }
            if (encrypted)
                throw new InvalidDataException("The XMind file is password-protected and cannot be read.");
        }
        throw new InvalidDataException("The XMind package has no content.json or content.xml.");
    }

    private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name) =>
        zip.Entries.FirstOrDefault(e => e.FullName.TrimStart('.', '/').Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool HasXMindEncryption(ZipArchive zip)
    {
        if (FindEntry(zip, "META-INF/manifest.xml") is not { } manifest)
            return false;
        try
        {
            var doc = LoadXml(ReadBounded(manifest), "XMind manifest.xml");
            return doc.Descendants().Any(e => e.Name.LocalName.Equals("encryption-data", StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static List<MindSheet> ReadXMindJson(byte[] bytes, ref int count, CancellationToken cancellationToken)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 1024 }); }
        catch (JsonException exception) { throw new InvalidDataException("The XMind content.json is damaged: " + exception.Message); }
        using (document)
        {
            // XMind writes an array of sheets; an object is read as one sheet.
            var sheets = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToList() : [document.RootElement];
            var result = new List<MindSheet>();
            foreach (var sheet in sheets.Where(s => s.ValueKind == JsonValueKind.Object))
            {
                if (!sheet.TryGetProperty("rootTopic", out var root) || root.ValueKind != JsonValueKind.Object)
                    continue;
                result.Add(new MindSheet(JsonText(sheet, "title"), [JsonTopic(root, 1, ref count, cancellationToken)]));
            }
            return NotEmpty(result);
        }
    }

    private static MindTopic JsonTopic(JsonElement topic, int depth, ref int count, CancellationToken cancellationToken)
    {
        Enter(depth, ref count, cancellationToken);
        var children = new List<MindTopic>();
        if (topic.TryGetProperty("children", out var group) && group.ValueKind == JsonValueKind.Object)
        {
            // Attached topics hang from their parent, callouts annotate it, detached ones float beside the map. Summaries are left out.
            foreach (var name in new[] { "attached", "callout", "detached" })
                if (group.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var child in list.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
                        children.Add(JsonTopic(child, depth + 1, ref count, cancellationToken));
        }
        return new MindTopic(JsonText(topic, "title") ?? "", JsonText(topic, "href"), ReadJsonNote(topic), children);
    }

    private static string? ReadJsonNote(JsonElement topic)
    {
        if (!topic.TryGetProperty("notes", out var notes) || notes.ValueKind != JsonValueKind.Object)
            return null;
        if (notes.TryGetProperty("plain", out var plain) && plain.ValueKind == JsonValueKind.Object
            && JsonText(plain, "content") is { } plainText && !string.IsNullOrWhiteSpace(plainText))
            return plainText;
        // Newer XMind releases store rich notes as Quill Delta ops; fall back to them when plain text is absent.
        if (notes.TryGetProperty("ops", out var opsObj) && opsObj.ValueKind == JsonValueKind.Object
            && opsObj.TryGetProperty("ops", out var ops) && ops.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var op in ops.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object))
                if (JsonText(op, "insert") is { } insert)
                    sb.Append(insert);
            var text = sb.ToString();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        return null;
    }

    private static string? JsonText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<MindSheet> ReadXMindXml(byte[] bytes, ref int count, CancellationToken cancellationToken)
    {
        var root = LoadXml(bytes, "XMind content.xml").Root!;
        var result = new List<MindSheet>();
        foreach (var sheet in root.Elements().Where(e => e.Name.LocalName == "sheet"))
        {
            if (sheet.Elements().FirstOrDefault(e => e.Name.LocalName == "topic") is { } top)
                result.Add(new MindSheet(Child(sheet, "title")?.Value, [XmlTopic(top, 1, ref count, cancellationToken)]));
        }
        return NotEmpty(result);
    }

    private static MindTopic XmlTopic(XElement topic, int depth, ref int count, CancellationToken cancellationToken)
    {
        Enter(depth, ref count, cancellationToken);
        var children = new List<MindTopic>();
        // <children><topics type="attached"><topic>…; "callout" annotates and "detached" floats; "summary" is left out.
        foreach (var group in Child(topic, "children")?.Elements().Where(e => e.Name.LocalName == "topics"
                     && (string?)e.Attribute("type") is { } type
                     && (type.Equals("attached", StringComparison.OrdinalIgnoreCase)
                         || type.Equals("callout", StringComparison.OrdinalIgnoreCase)
                         || type.Equals("detached", StringComparison.OrdinalIgnoreCase))) ?? [])
            foreach (var child in group.Elements().Where(e => e.Name.LocalName == "topic"))
                children.Add(XmlTopic(child, depth + 1, ref count, cancellationToken));
        var notes = Child(topic, "notes");
        var plain = Child(notes, "plain");
        var note = Child(plain, "content")?.Value ?? plain?.Value;
        if (string.IsNullOrWhiteSpace(note))
            note = HtmlText(Child(notes, "html"));
        var link = topic.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value;
        return new MindTopic(Child(topic, "title")?.Value ?? "", link, string.IsNullOrWhiteSpace(note) ? null : note, children);
    }

    // ---- FreeMind / Freeplane ------------------------------------------------------------------------------------

    internal static List<MindSheet> ReadFreeMind(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxBytes)
            throw new InvalidDataException("The mind map is too large to read.");
        var root = LoadXml(File.ReadAllBytes(path), "FreeMind map").Root!;
        if (root.Name.LocalName != "map")
            throw new InvalidDataException("The file is not a FreeMind or Freeplane map (no <map> element).");
        var count = 0;
        var top = new List<MindTopic>();
        foreach (var node in root.Elements().Where(e => e.Name.LocalName == "node"))
            top.Add(FreeMindTopic(node, 1, ref count, cancellationToken));
        return NotEmpty([new MindSheet(null, top)], top.Count);
    }

    private static MindTopic FreeMindTopic(XElement node, int depth, ref int count, CancellationToken cancellationToken)
    {
        Enter(depth, ref count, cancellationToken);
        var children = new List<MindTopic>();
        foreach (var child in node.Elements().Where(e => e.Name.LocalName == "node"))
            children.Add(FreeMindTopic(child, depth + 1, ref count, cancellationToken));
        // The text is the TEXT attribute; a node with formatted text keeps it as HTML in <richcontent TYPE="NODE">.
        var attr = (string?)node.Attribute("TEXT");
        var text = !string.IsNullOrWhiteSpace(attr) ? attr : HtmlText(Rich(node, "NODE")) ?? attr ?? "";
        // Notes live in <richcontent TYPE="NOTE"> (FreeMind 0.9+, Freeplane), Freeplane's <richcontent TYPE="DETAILS">,
        // or the older FreeMind 0.8 NodeNote hook.
        var hookNote = node.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "hook"
                && string.Equals((string?)e.Attribute("NAME"), "accessories/plugins/NodeNote.properties", StringComparison.OrdinalIgnoreCase))
            is { } hook
            ? Child(hook, "text")?.Value
            : null;
        var note = string.Join("\n", new[] { HtmlText(Rich(node, "DETAILS")), HtmlText(Rich(node, "NOTE")), hookNote }.Where(n => !string.IsNullOrWhiteSpace(n)));
        return new MindTopic(text, (string?)node.Attribute("LINK"), note.Length == 0 ? null : note, children);
    }

    private static XElement? Rich(XElement node, string type) =>
        node.Elements().FirstOrDefault(e => e.Name.LocalName == "richcontent" && string.Equals((string?)e.Attribute("TYPE"), type, StringComparison.OrdinalIgnoreCase));

    /// <summary>The text of an HTML fragment: one line per block, blanks collapsed, scripts and styles ignored.</summary>
    private static string? HtmlText(XElement? html)
    {
        if (html is null)
            return null;
        var text = new StringBuilder();
        foreach (var part in html.DescendantNodes())
        {
            if (part is XElement element)
            {
                var tag = element.Name.LocalName.ToLowerInvariant();
                if (tag is "p" or "br" or "div" or "li" or "tr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                    text.Append('\n');
                else if (tag is "td" or "th")
                    text.Append(' ');
            }
            else if (part is XText run && !run.Ancestors().Any(a => a.Name.LocalName.ToLowerInvariant() is "head" or "style" or "script"))
            {
                text.Append(run.Value.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ')); // source line breaks are spaces in HTML
            }
        }
        var lines = text.ToString().Split('\n').Select(l => string.Join(' ', l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(l => l.Length > 0);
        var result = string.Join("\n", lines);
        return result.Length == 0 ? null : result;
    }

    // ---- shared reading -----------------------------------------------------------------------------------------

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    private static XDocument LoadXml(byte[] bytes, string what)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
            });
            var document = XDocument.Load(reader);
            return document.Root is null ? throw new InvalidDataException($"The {what} is empty.") : document;
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"The {what} is damaged: {exception.Message}");
        }
    }

    private static byte[] ReadBounded(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
                throw new InvalidDataException("The mind map is too large to read.");
        }
        return buffer.ToArray();
    }

    private static void Enter(int depth, ref int count, CancellationToken cancellationToken)
    {
        if (depth > MaxDepth)
            throw new InvalidDataException($"The mind map is nested more than {MaxDepth} levels deep.");
        if (++count > MaxTopics)
            throw new InvalidDataException($"The mind map has more than {MaxTopics} topics.");
        if ((count & 0xFFF) == 0)
            cancellationToken.ThrowIfCancellationRequested();
    }

    private static List<MindSheet> NotEmpty(List<MindSheet> sheets, int roots = 1) =>
        sheets.Count == 0 || roots == 0 ? throw new InvalidDataException("The file holds no mind map topics.") : sheets;

    // ---- Markdown -------------------------------------------------------------------------------------------------

    internal static string ToMarkdown(IReadOnlyList<MindSheet> sheets, CancellationToken cancellationToken)
    {
        var markdown = new StringBuilder();
        var named = sheets.Count > 1;
        foreach (var sheet in sheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var level = 1;
            // Several sheets: each gets its own heading and its root topic goes one level down.
            if (named && !string.IsNullOrWhiteSpace(sheet.Title))
            {
                markdown.Append("# ").Append(OneLine(Escape(sheet.Title!))).Append("\n\n");
                level = 2;
            }
            foreach (var root in sheet.Roots)
            {
                markdown.Append('#', level).Append(' ').Append(OneLine(Inline(root.Text, root.Link, "(untitled)"))).Append("\n\n");
                AppendNote(markdown, root.Note, "");
                foreach (var child in root.Children)
                    AppendBullet(markdown, child, 0);
                markdown.Append('\n');
            }
        }
        return markdown.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>Appends the topic as a bullet, then its topics one level further in. Iterative: a deep map can't overflow the stack.</summary>
    private static void AppendBullet(StringBuilder markdown, MindTopic start, int startLevel)
    {
        var pending = new Stack<(MindTopic Topic, int Level)>();
        pending.Push((start, startLevel));
        while (pending.Count > 0)
        {
            var (topic, level) = pending.Pop();
            var indent = new string(' ', level * 2);
            if (topic.Text.Trim().Length == 0 && ValidLink(topic.Link) is null && topic.Children.Count == 0 && string.IsNullOrWhiteSpace(topic.Note))
                continue;
            // A hard break (two spaces) keeps the lines of a multi-line topic in one bullet.
            var text = Inline(topic.Text, topic.Link, "(untitled)").Replace("\n", "  \n" + indent + "  ");
            markdown.Append(indent).Append("- ").Append(text).Append('\n');
            AppendNote(markdown, topic.Note, indent + "  ");
            for (var i = topic.Children.Count - 1; i >= 0; i--)
                pending.Push((topic.Children[i], level + 1));
        }
    }

    private static void AppendNote(StringBuilder markdown, string? note, string indent)
    {
        if (string.IsNullOrWhiteSpace(note))
            return;
        var lines = note.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(Escape).ToList();
        for (var i = 0; i < lines.Count; i++)
            markdown.Append(indent).Append("> ").Append(lines[i]).Append(i < lines.Count - 1 ? "  \n" : "\n");
        if (indent.Length == 0)
            markdown.Append('\n');
    }

    private static Uri? ValidLink(string? link) =>
        Uri.TryCreate(link?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri : null;

    /// <summary>A topic's text as Markdown: escaped, and a link when the topic has a web address.</summary>
    private static string Inline(string text, string? link, string whenEmpty)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(Escape).ToList();
        if (ValidLink(link) is { } uri)
        {
            var label = lines.Count == 0 ? Escape(uri.AbsoluteUri) : string.Join("\n", lines);
            return $"[{label}]({uri.AbsoluteUri.Replace("(", "%28").Replace(")", "%29")})";
        }
        return lines.Count == 0 ? whenEmpty : string.Join("\n", lines);
    }

    private static string OneLine(string text) => text.Replace('\n', ' ');

    /// <summary>Backslash-escapes what Markdown would read as formatting or markup, and a start that would open a heading, quote, rule or list.</summary>
    private static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<')
                escaped.Append('\\');
            escaped.Append(c);
        }
        var result = escaped.ToString();
        var digits = 0;
        while (digits < result.Length && char.IsAsciiDigit(result[digits]))
            digits++;
        if (digits > 0 && digits < result.Length && result[digits] is '.' or ')')
            return result.Insert(digits, "\\");
        return result.Length > 0 && result[0] is '#' or '>' or '+' or '-' or '=' or '|' or '~' ? "\\" + result : result;
    }
}
