using System.Diagnostics;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Block = Markdig.Syntax.Block;
using Inline = Markdig.Syntax.Inlines.Inline;
using Table = Markdig.Extensions.Tables.Table;
using TableCell = Markdig.Extensions.Tables.TableCell;
using TableRow = Markdig.Extensions.Tables.TableRow;
using Documents = System.Windows.Documents;

namespace M365PhotoEdit.App.Services;

public static class MarkdownRenderer
{
    private static readonly FontFamily CodeFont = new("Consolas");
    private static readonly Brush CodeBackground = new SolidColorBrush(Color.FromRgb(0xEA, 0xF0, 0xFC));

    public static FlowDocument Render(string markdown)
    {
        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 14,
            PagePadding = new Thickness(12),
            TextAlignment = TextAlignment.Left
        };
        var pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();
        AddBlocks(document.Blocks, Markdown.Parse(markdown, pipeline));
        return document;
    }

    private static void AddBlocks(BlockCollection target, ContainerBlock source)
    {
        foreach (Block block in source) target.Add(ConvertBlock(block));
    }

    private static Documents.Block ConvertBlock(Block block)
    {
        switch (block)
        {
            case HeadingBlock heading:
                var title = Paragraph(heading.Inline);
                title.FontSize = heading.Level switch { 1 => 24, 2 => 19, _ => 16 };
                title.FontWeight = FontWeights.SemiBold;
                title.Margin = new Thickness(0, 16, 0, 8);
                return title;
            case ParagraphBlock paragraph:
                return Paragraph(paragraph.Inline);
            case ListBlock list:
                var converted = new List
                {
                    MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc
                };
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var listItem = new ListItem();
                    AddBlocks(listItem.Blocks, item);
                    converted.ListItems.Add(listItem);
                }
                return converted;
            case Table table:
                return ConvertTable(table);
            case CodeBlock code:
                return new Paragraph(new Run(code.Lines.ToString()))
                {
                    FontFamily = CodeFont,
                    Background = CodeBackground,
                    Padding = new Thickness(10)
                };
            case ContainerBlock container:
                var section = new Section();
                AddBlocks(section.Blocks, container);
                return section;
            case LeafBlock leaf:
                return new Paragraph(new Run(leaf.Lines.ToString()));
            default:
                return new Paragraph();
        }
    }

    private static Documents.Table ConvertTable(Table source)
    {
        var table = new Documents.Table { CellSpacing = 0 };
        int columns = source.OfType<TableRow>().Max(row => row.Count);
        for (int i = 0; i < columns; i++) table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var sourceRow in source.OfType<TableRow>())
        {
            var row = new Documents.TableRow
            {
                FontWeight = sourceRow.IsHeader ? FontWeights.SemiBold : FontWeights.Normal
            };
            foreach (var sourceCell in sourceRow.OfType<TableCell>())
            {
                var cell = new Documents.TableCell
                {
                    Padding = new Thickness(8, 4, 8, 4),
                    BorderBrush = Brushes.LightGray,
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
                AddBlocks(cell.Blocks, sourceCell);
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        table.RowGroups.Add(group);
        return table;
    }

    private static Paragraph Paragraph(ContainerInline? source)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 4, 0, 4) };
        if (source is not null) AddInlines(paragraph.Inlines, source);
        return paragraph;
    }

    private static void AddInlines(InlineCollection target, ContainerInline source)
    {
        foreach (Inline inline in source)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    target.Add(new Run(code.Content) { FontFamily = CodeFont, Background = CodeBackground });
                    break;
                case LineBreakInline lineBreak:
                    target.Add(lineBreak.IsHard ? new LineBreak() : new Run(" "));
                    break;
                case EmphasisInline emphasis:
                    Span span = emphasis.DelimiterCount >= 2 ? new Bold() : new Italic();
                    AddInlines(span.Inlines, emphasis);
                    target.Add(span);
                    break;
                case LinkInline link:
                    if (Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                    {
                        var hyperlink = new Hyperlink { NavigateUri = uri, ToolTip = uri.AbsoluteUri };
                        hyperlink.RequestNavigate += (_, e) =>
                        {
                            OpenLink(e.Uri);
                            e.Handled = true;
                        };
                        AddInlines(hyperlink.Inlines, link);
                        target.Add(hyperlink);
                    }
                    else
                        AddInlines(target, link);
                    break;
                case ContainerInline container:
                    AddInlines(target, container);
                    break;
                default:
                    target.Add(new Run(inline.ToString()));
                    break;
            }
        }
    }

    private static void OpenLink(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            MessageBox.Show($"Could not open {uri.AbsoluteUri}\n{ex.Message}", "Open link");
        }
    }
}
