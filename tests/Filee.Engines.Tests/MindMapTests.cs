// Mind maps (XMind .xmind, FreeMind / Freeplane .mm; issues #1004, #1543) read as a Markdown outline: both XMind formats
// (content.json and the older content.xml), callouts, Quill Delta notes, password-protected packages, FreeMind's TEXT
// attribute, Freeplane's formatted text and details, legacy FreeMind 0.8 notes, codepage XML declarations, notes and
// links, what Markdown would misread, the routes onward (HTML, TXT, DOCX), and files that are damaged or built to hurt
// the reader. The files are built here (a ZIP of the parts, or the XML), so the tests run without sample documents.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Text;

namespace Filee.Engines.Tests;

public class MindMapTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string SampleJson = """
        [{
          "id": "s1", "title": "Plan",
          "rootTopic": {
            "title": "Launch",
            "children": {
              "attached": [
                { "title": "Goals", "children": { "attached": [ { "title": "Ship" }, { "title": "Test" } ] } },
                { "title": "Docs", "href": "https://example.com/a(b)", "notes": { "plain": { "content": "Remember\nthe changelog" } } }
              ],
              "callout": [ { "title": "Check dates" } ],
              "detached": [ { "title": "Floating idea" } ],
              "summary": [ { "title": "Not an outline topic" } ]
            }
          }
        }]
        """;

    private string Sample(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private string XMind(params (string Name, string Content)[] parts)
    {
        var path = Path.Combine(fx.NewFolder(), "map.xmind");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in parts)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        return path;
    }

    private async Task<string> ConvertToPathAsync(string input, string target = "md")
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private async Task<string> ReadAsync(string input, string target = "md") =>
        await File.ReadAllTextAsync(await ConvertToPathAsync(input, target), TestContext.Current.CancellationToken);

    private async Task<string> FailureOf(string input)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "md" });
        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
        return string.Join(" ", job.Files.Select(f => f.ErrorDetail));
    }

    [Fact]
    public async Task An_xmind_map_becomes_an_outline_with_links_callouts_and_notes()
    {
        var markdown = await ReadAsync(XMind(("content.json", SampleJson), ("metadata.json", "{}")));

        Assert.Equal("""
            # Launch

            - Goals
              - Ship
              - Test
            - [Docs](https://example.com/a%28b%29)
              > Remember  
              > the changelog
            - Check dates
            - Floating idea

            """.ReplaceLineEndings("\n"), markdown);
    }

    [Fact]
    public async Task Xmind_quill_delta_notes_are_read_when_plain_text_is_absent()
    {
        var json = """
            [{
              "rootTopic": {
                "title": "Notes",
                "children": {
                  "attached": [
                    {
                      "title": "Item",
                      "notes": {
                        "ops": {
                          "ops": [
                            { "insert": "First line\n" },
                            { "insert": "Second", "attributes": { "bold": true } },
                            { "insert": " line\n" }
                          ]
                        }
                      }
                    }
                  ]
                }
              }
            }]
            """;

        var markdown = await ReadAsync(XMind(("content.json", json)));

        Assert.Equal("# Notes\n\n- Item\n  > First line  \n  > Second line\n", markdown);
    }

    [Fact]
    public async Task The_older_xmind_format_with_content_xml_reads_the_same_outline()
    {
        var xml = """
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <xmap-content xmlns="urn:xmind:xmap:xmlns:content:2.0" xmlns:xlink="http://www.w3.org/1999/xlink" version="2.0">
              <sheet id="s1"><topic id="t0"><title>Launch</title>
                <children><topics type="attached">
                  <topic id="t1"><title>Goals</title><children><topics type="attached">
                    <topic id="t2"><title>Ship</title></topic><topic id="t3"><title>Test</title></topic>
                  </topics></children></topic>
                  <topic id="t4" xlink:href="https://example.com/"><title>Docs</title><notes><plain>Remember</plain></notes></topic>
                </topics><topics type="callout"><topic id="t7"><title>Check dates</title></topic></topics>
                <topics type="detached"><topic id="t5"><title>Floating idea</title></topic></topics>
                <topics type="summary"><topic id="t6"><title>Not an outline topic</title></topic></topics></children>
              </topic><title>Plan</title></sheet>
            </xmap-content>
            """;

        var markdown = await ReadAsync(XMind(("content.xml", xml)));

        Assert.Equal("# Launch\n\n- Goals\n  - Ship\n  - Test\n- [Docs](https://example.com/)\n  > Remember\n- Check dates\n- Floating idea\n", markdown);
    }

    [Fact]
    public async Task Several_xmind_sheets_each_get_a_heading()
    {
        var json = """
            [{ "title": "First", "rootTopic": { "title": "A", "children": { "attached": [ { "title": "a1" } ] } } },
             { "title": "Second", "rootTopic": { "title": "B" } }]
            """;

        Assert.Equal("# First\n\n## A\n\n- a1\n\n# Second\n\n## B\n", await ReadAsync(XMind(("content.json", json))));
    }

    [Fact]
    public async Task A_freemind_and_freeplane_map_reads_text_richcontent_details_notes_and_hooks()
    {
        var mm = """
            <map version="freeplane 1.9.13">
              <node ID="ID_1" TEXT="Trip" COLOR="#ff0000">
                <font NAME="SansSerif" SIZE="20"/>
                <node ID="ID_2" TEXT="Flights" POSITION="right" LINK="https://example.com/flights">
                  <richcontent TYPE="DETAILS"><html><body><p>Direct only</p></body></html></richcontent>
                  <richcontent TYPE="NOTE"><html><head></head><body><p>Book early</p><p>Window seat</p></body></html></richcontent>
                </node>
                <node ID="ID_3" TEXT="" POSITION="left"><richcontent TYPE="NODE"><html><head><style>p {x}</style></head><body><p>Hotel  and
                   <b>food</b></p></body></html></richcontent>
                  <node ID="ID_4" TEXT="Paris">
                    <hook NAME="accessories/plugins/NodeNote.properties"><text>Legacy note</text></hook>
                  </node>
                </node>
              </node>
            </map>
            """;

        var markdown = await ReadAsync(Sample("trip.mm", Encoding.UTF8.GetBytes(mm)));

        Assert.Equal("# Trip\n\n- [Flights](https://example.com/flights)\n  > Direct only  \n  > Book early  \n  > Window seat\n- Hotel and food\n  - Paris\n    > Legacy note\n", markdown);
    }

    [Fact]
    public async Task A_freemind_file_with_a_legacy_codepage_xml_declaration_reads()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var xml = """<?xml version="1.0" encoding="ISO-8859-1"?><map version="1.0.1"><node TEXT="Café"><node TEXT="Crème brûlée"/></node></map>""";
        var bytes = Encoding.GetEncoding("ISO-8859-1").GetBytes(xml);

        var markdown = await ReadAsync(Sample("latin1.mm", bytes));

        Assert.Equal("# Café\n\n- Crème brûlée\n", markdown);
    }

    [Fact]
    public async Task Text_that_markdown_would_misread_is_escaped_and_c_sharp_stays_readable()
    {
        var json = """
            [{ "rootTopic": { "title": "1. Start", "children": { "attached": [
              { "title": "C# and *bold* snake_case [x] <b>" }, { "title": "- not a list" }, { "title": "# not a heading" },
              { "title": "javascript link", "href": "javascript:alert(1)" }, { "title": "Two\nlines" },
              { "title": "", "href": "https://example.com/bare" }, { "title": "" } ] } } }]
            """;

        var markdown = await ReadAsync(XMind(("content.json", json)));

        Assert.Equal(
            "# 1\\. Start\n\n- C# and \\*bold\\* snake\\_case \\[x\\] \\<b>\n- \\- not a list\n- \\# not a heading\n- javascript link\n- Two  \n  lines\n- [https://example.com/bare](https://example.com/bare)\n",
            markdown);
    }

    [Fact]
    public async Task A_map_reaches_html_txt_and_docx_through_markdown()
    {
        var xmind = XMind(("content.json", SampleJson));

        var html = await ReadAsync(xmind, "html");
        Assert.Contains("<h1", html);
        Assert.Contains("<li>", html);
        Assert.Contains("<blockquote>", html);
        Assert.Contains("Ship", html);

        var txt = await ReadAsync(xmind, "txt");
        Assert.Contains("Launch", txt);
        Assert.Contains("Ship", txt);

        var docx = await ConvertToPathAsync(xmind, "docx");
        using var zip = ZipFile.OpenRead(docx);
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        var docXml = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Launch", docXml);
        Assert.Contains("Ship", docXml);
    }

    [Fact]
    public void Mind_maps_are_read_only_and_reach_markdown_in_one_step()
    {
        var planner = fx.Catalog.CreatePlanner();

        Assert.Equal("markdown", Assert.Single(planner.Plan("xmind", "md")!.Steps).Converter.Id);
        Assert.Equal("markdown", Assert.Single(planner.Plan("mm", "md")!.Steps).Converter.Id);
        Assert.Equal("markdown", planner.Plan("xmind", "html")!.Steps[0].Converter.Id);
        Assert.Equal("markdown", planner.Plan("mm", "docx")!.Steps[0].Converter.Id);
        Assert.Null(planner.Plan("md", "xmind"));
        Assert.Null(planner.Plan("html", "mm"));
    }

    [Fact]
    public async Task A_password_protected_xmind_package_is_refused_with_a_message()
    {
        var manifest = """
            <?xml version="1.0" encoding="UTF-8"?>
            <manifest xmlns="urn:xmind:xmap:xmlns:manifest:1.0">
              <file-entry full-path="content.json" media-type="application/json">
                <encryption-data checksum="abc"><algorithm algorithm-name="AES/CBC/PKCS5Padding"/></encryption-data>
              </file-entry>
            </manifest>
            """;

        Assert.Contains("password-protected", await FailureOf(XMind(("META-INF/manifest.xml", manifest), ("content.json", "encrypted-bytes"))));
    }

    [Fact]
    public async Task A_file_that_is_no_zip_or_has_no_map_fails_with_a_message_and_leaves_no_output()
    {
        Assert.Contains("not an XMind package", await FailureOf(Sample("text.xmind", "just text"u8.ToArray())));
        Assert.Contains("no content.json or content.xml", await FailureOf(XMind(("metadata.json", "{}"))));
        Assert.Contains("damaged", await FailureOf(XMind(("content.json", "[{ broken"))));
        Assert.Contains("no mind map topics", await FailureOf(XMind(("content.json", "[]"))));
        Assert.Contains("damaged", await FailureOf(Sample("bad.mm", "<map><node TEXT=\"a\">"u8.ToArray())));
        Assert.Contains("no <map> element", await FailureOf(Sample("other.mm", "<html/>"u8.ToArray())));
        Assert.Contains("no mind map topics", await FailureOf(Sample("empty.mm", "<map/>"u8.ToArray())));
    }

    [Fact]
    public async Task A_dtd_with_entities_is_refused_and_never_expanded()
    {
        var bomb = """<!DOCTYPE map [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]><map><node TEXT="&b;"/></map>""";

        Assert.Contains("damaged", await FailureOf(Sample("bomb.mm", Encoding.UTF8.GetBytes(bomb))));
    }

    [Fact]
    public async Task A_map_nested_deeper_than_the_limit_is_refused_and_a_deep_one_below_it_reads()
    {
        string Nested(int levels) => string.Concat(Enumerable.Range(0, levels).Select(i => $"<node TEXT=\"n{i}\">")) + string.Concat(Enumerable.Repeat("</node>", levels));

        Assert.Contains("levels deep", await FailureOf(Sample("deep.mm", Encoding.UTF8.GetBytes($"<map>{Nested(MindMap.MaxDepth + 1)}</map>"))));

        var markdown = await ReadAsync(Sample("fine.mm", Encoding.UTF8.GetBytes($"<map>{Nested(MindMap.MaxDepth)}</map>")));
        Assert.Contains($"- n{MindMap.MaxDepth - 1}", markdown);
    }

    [Fact]
    public async Task Failed_conversion_leaves_an_existing_output_file_untouched()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "broken.mm");
        var existing = Path.Combine(folder, "broken.md");
        await File.WriteAllTextAsync(input, "<map><node TEXT=\"unclosed\">", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(existing, "keep existing outline", TestContext.Current.CancellationToken);

        var preset = new Preset
        {
            TargetFormat = "md",
            Output = { Location = OutputLocation.SameFolder, Conflict = ConflictPolicy.Overwrite },
        };
        var job = await fx.ConvertAsync([input], preset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("keep existing outline", await File.ReadAllTextAsync(existing, TestContext.Current.CancellationToken));
    }
}
