using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace Lim.Desktop.App.Views;

public static partial class MarkdownRichText
{
    private static readonly MediaBrush InkBrush = Freeze(new SolidColorBrush(MediaColor.FromRgb(0x1E, 0x1B, 0x24)));
    private static readonly MediaBrush AccentBrush = Freeze(new SolidColorBrush(MediaColor.FromRgb(0x7E, 0x53, 0x94)));
    private static readonly MediaBrush CodeBgBrush = Freeze(new SolidColorBrush(MediaColor.FromRgb(0xF3, 0xED, 0xF7)));
    private static readonly MediaBrush CodeFgBrush = Freeze(new SolidColorBrush(MediaColor.FromRgb(0x5B, 0x34, 0x70)));
    private static readonly MediaBrush CodeBorderBrush = Freeze(new SolidColorBrush(MediaColor.FromRgb(0xDF, 0xD3, 0xEA)));
    private static readonly MediaBrush QuoteFgBrush = Freeze(new SolidColorBrush(MediaColor.FromRgb(0x52, 0x4A, 0x5E)));
    private static readonly MediaFontFamily MonoFont = new("Consolas, Cascadia Mono, Courier New");

    public static readonly DependencyProperty MarkdownProperty =
        DependencyProperty.RegisterAttached(
            "Markdown",
            typeof(string),
            typeof(MarkdownRichText),
            new PropertyMetadata(string.Empty, OnMarkdownChanged));

    public static string GetMarkdown(DependencyObject obj) => (string)obj.GetValue(MarkdownProperty);
    public static void SetMarkdown(DependencyObject obj, string value) => obj.SetValue(MarkdownProperty, value);

    private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.RichTextBox rtb)
        {
            return;
        }

        // Forward mouse wheel to parent ScrollViewer so scrolling chat feels seamless
        rtb.PreviewMouseWheel -= ForwardMouseWheelToParent;
        rtb.PreviewMouseWheel += ForwardMouseWheelToParent;

        string md = e.NewValue as string ?? string.Empty;
        rtb.Document = BuildDocument(md, rtb.FontFamily, rtb.FontSize);
    }

    private static void ForwardMouseWheelToParent(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject d || e.Handled)
        {
            return;
        }

        DependencyObject? parent = VisualTreeHelper.GetParent(d);
        while (parent is not null and not ScrollViewer)
        {
            parent = VisualTreeHelper.GetParent(parent);
        }

        if (parent is ScrollViewer sv)
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta / 2.5);
            e.Handled = true;
        }
    }

    private static FlowDocument BuildDocument(string markdown, MediaFontFamily baseFont, double baseFontSize)
    {
        FlowDocument doc = new()
        {
            PagePadding = new Thickness(0),
            FontFamily = baseFont,
            FontSize = baseFontSize > 0 ? baseFontSize : 14,
            Foreground = InkBrush,
            TextAlignment = TextAlignment.Left
        };

        if (string.IsNullOrEmpty(markdown))
        {
            return doc;
        }

        string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        bool inCodeBlock = false;
        List<string> codeLines = [];

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmedStart = line.TrimStart();

            if (trimmedStart.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCodeBlock)
                {
                    inCodeBlock = true;
                    codeLines.Clear();
                }
                else
                {
                    doc.Blocks.Add(CreateCodeBlock(string.Join('\n', codeLines)));
                    codeLines.Clear();
                    inCodeBlock = false;
                }
                continue;
            }

            if (inCodeBlock)
            {
                codeLines.Add(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            // Horizontal rule
            if (HrRegex().IsMatch(trimmedStart))
            {
                doc.Blocks.Add(new BlockUIContainer(new Border
                {
                    Height = 1,
                    Background = CodeBorderBrush,
                    Margin = new Thickness(0, 6, 0, 6)
                }));
                continue;
            }

            // Headings (# .. ####)
            Match headingMatch = HeadingRegex().Match(trimmedStart);
            if (headingMatch.Success)
            {
                int level = headingMatch.Groups[1].Value.Length;
                Paragraph hp = new()
                {
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 8, 0, 4),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = level switch { 1 => 18, 2 => 16, 3 => 15, _ => 14 },
                    LineHeight = 22
                };
                AppendInlines(hp.Inlines, headingMatch.Groups[2].Value.Trim());
                doc.Blocks.Add(hp);
                continue;
            }

            // Blockquote (> ...)
            if (trimmedStart.StartsWith("> ", StringComparison.Ordinal) || trimmedStart == ">")
            {
                string quoteText = trimmedStart.Length > 2 ? trimmedStart[2..] : string.Empty;
                Paragraph qp = new()
                {
                    Margin = new Thickness(0, 2, 0, 4),
                    Padding = new Thickness(10, 2, 4, 2),
                    BorderBrush = AccentBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Foreground = QuoteFgBrush,
                    LineHeight = 20
                };
                AppendInlines(qp.Inlines, quoteText);
                doc.Blocks.Add(qp);
                continue;
            }

            // Bullet list (- item / * item) with indentation support
            Match bulletMatch = BulletRegex().Match(line);
            if (bulletMatch.Success)
            {
                int indentSpaces = bulletMatch.Groups[1].Value.Length;
                double leftMargin = 8 + Math.Min(indentSpaces, 8) * 6;
                Paragraph bp = new()
                {
                    Margin = new Thickness(leftMargin, 1, 0, 3),
                    TextIndent = -12,
                    LineHeight = 20
                };
                bp.Inlines.Add(new Run("•  ") { Foreground = AccentBrush, FontWeight = FontWeights.Bold });
                AppendInlines(bp.Inlines, bulletMatch.Groups[2].Value.Trim());
                doc.Blocks.Add(bp);
                continue;
            }

            // Numbered list (1. item)
            Match numMatch = OrderedListRegex().Match(line);
            if (numMatch.Success)
            {
                int indentSpaces = numMatch.Groups[1].Value.Length;
                double leftMargin = 10 + Math.Min(indentSpaces, 8) * 6;
                Paragraph np = new()
                {
                    Margin = new Thickness(leftMargin, 1, 0, 3),
                    TextIndent = -16,
                    LineHeight = 20
                };
                np.Inlines.Add(new Run(numMatch.Groups[2].Value + ". ") { Foreground = AccentBrush, FontWeight = FontWeights.SemiBold });
                AppendInlines(np.Inlines, numMatch.Groups[3].Value.Trim());
                doc.Blocks.Add(np);
                continue;
            }

            // Standard paragraph
            Paragraph p = new()
            {
                Margin = new Thickness(0, 0, 0, 6),
                LineHeight = 20
            };
            AppendInlines(p.Inlines, line);
            doc.Blocks.Add(p);
        }

        if (inCodeBlock && codeLines.Count > 0)
        {
            doc.Blocks.Add(CreateCodeBlock(string.Join('\n', codeLines)));
        }

        if (doc.Blocks.LastBlock is Paragraph lastPara)
        {
            lastPara.Margin = new Thickness(lastPara.Margin.Left, lastPara.Margin.Top, lastPara.Margin.Right, 0);
        }

        return doc;
    }

    private static Paragraph CreateCodeBlock(string code)
    {
        return new Paragraph(new Run(code))
        {
            FontFamily = MonoFont,
            FontSize = 13,
            Foreground = CodeFgBrush,
            Background = CodeBgBrush,
            BorderBrush = CodeBorderBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 4, 0, 8),
            LineHeight = 18
        };
    }

    private static void AppendInlines(InlineCollection target, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        int pos = 0;
        foreach (Match m in InlineTokenRegex().Matches(text))
        {
            if (m.Index > pos)
            {
                target.Add(new Run(text[pos..m.Index]));
            }

            if (m.Groups["code"].Success)
            {
                target.Add(new Run(" " + m.Groups["code"].Value + " ")
                {
                    FontFamily = MonoFont,
                    FontSize = 13,
                    Background = CodeBgBrush,
                    Foreground = CodeFgBrush
                });
            }
            else if (m.Groups["linkLabel"].Success)
            {
                string label = m.Groups["linkLabel"].Value;
                string url = m.Groups["linkUrl"].Value.Trim();
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
                    (uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                     uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)))
                {
                    Hyperlink link = new(new Run(label))
                    {
                        NavigateUri = uri,
                        Foreground = AccentBrush,
                        ToolTip = uri.AbsoluteUri,
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    link.RequestNavigate += (_, args) =>
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true });
                        }
                        catch
                        {
                        }
                        args.Handled = true;
                    };
                    target.Add(link);
                }
                else
                {
                    target.Add(new Run(label));
                }
            }
            else if (m.Groups["bold"].Success)
            {
                Bold bold = new();
                AppendInlines(bold.Inlines, m.Groups["bold"].Value);
                target.Add(bold);
            }
            else if (m.Groups["italic"].Success)
            {
                Italic italic = new();
                AppendInlines(italic.Inlines, m.Groups["italic"].Value);
                target.Add(italic);
            }
            else if (m.Groups["strike"].Success)
            {
                Run strike = new(m.Groups["strike"].Value) { TextDecorations = TextDecorations.Strikethrough };
                target.Add(strike);
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
        {
            target.Add(new Run(text[pos..]));
        }
    }

    private static SolidColorBrush Freeze(SolidColorBrush b)
    {
        b.Freeze();
        return b;
    }

    [GeneratedRegex(@"^(#{1,4})\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^(\s*)[-*•]\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(\s*)(\d+)\.\s+(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex OrderedListRegex();

    [GeneratedRegex(@"^(-{3,}|\*{3,}|_{3,})$", RegexOptions.CultureInvariant)]
    private static partial Regex HrRegex();

    [GeneratedRegex(
        @"`(?<code>[^`\r\n]+)`|" +
        @"\[(?<linkLabel>[^\]\r\n]+)\]\((?<linkUrl>https?://[^\s\)\r\n]+)\)|" +
        @"\*\*(?<bold>(?:(?!\*\*).)+)\*\*|" +
        @"__(?<bold>(?:(?!__).)+)__|" +
        @"~~(?<strike>(?:(?!~~).)+)~~|" +
        @"(?<!\*)\*(?!\s)(?<italic>[^*\r\n]+?)(?<!\s)\*(?!\*)",
        RegexOptions.CultureInvariant)]
    private static partial Regex InlineTokenRegex();
}
