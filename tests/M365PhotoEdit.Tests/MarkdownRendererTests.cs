using System.Windows.Documents;
using M365PhotoEdit.App.Services;

namespace M365PhotoEdit.Tests;

public sealed class MarkdownRendererTests
{
    [Fact]
    public void RendersMarkupAndOnlyLinksHttps() => PhotoImageServiceTests.RunSta(() =>
    {
        var document = MarkdownRenderer.Render("""
            # Title

            **bold** `code` [docs](https://learn.microsoft.com) [local](file:///C:/x.exe)

            - item

            | A | B |
            | --- | --- |
            | 1 | 2 |
            """);
        var text = new TextRange(document.ContentStart, document.ContentEnd).Text;
        Assert.DoesNotContain("**", text);
        Assert.DoesNotContain("# ", text);
        Assert.Contains("local", text);
        Assert.Single(document.Blocks.OfType<List>());
        Assert.Equal(2, Assert.Single(document.Blocks.OfType<Table>()).RowGroups[0].Rows.Count);
        var body = document.Blocks.OfType<Paragraph>().ElementAt(1);
        var link = Assert.Single(body.Inlines.OfType<Hyperlink>());
        Assert.Equal("https://learn.microsoft.com/", link.NavigateUri.AbsoluteUri);
    });
}
