using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SlimeHelper
{
    /// <summary>
    /// Lightweight zero-dependency WPF Markdown renderer for TextBlock.
    /// Supports fenced code blocks, headings, bullet lists, bold, italic, and inline code.
    /// </summary>
    public static class MarkdownHelper
    {
        private static readonly Brush CodeForeground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A5D6FF"));
        private static readonly Brush CodeBackground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#151926"));
        private static readonly Brush HeadingForeground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF"));
        private static readonly FontFamily MonoFont = new("Consolas");

        private static readonly Regex InlineTokenRegex = new(
            @"`(?<code>[^`\r\n]+)`|\*\*(?<bold>[^*\r\n]+)\*\*|(?<!\*)\*(?<italic>[^*\r\n]+)\*(?!\*)",
            RegexOptions.Compiled);

        public static readonly DependencyProperty MarkdownProperty =
            DependencyProperty.RegisterAttached(
                "Markdown",
                typeof(string),
                typeof(MarkdownHelper),
                new PropertyMetadata(string.Empty, OnMarkdownChanged));

        public static string GetMarkdown(DependencyObject obj) => (string)obj.GetValue(MarkdownProperty);
        public static void SetMarkdown(DependencyObject obj, string value) => obj.SetValue(MarkdownProperty, value);

        private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb) return;
            RenderMarkdown(tb, e.NewValue as string ?? "");
        }

        private static void RenderMarkdown(TextBlock tb, string markdown)
        {
            tb.Inlines.Clear();
            if (string.IsNullOrEmpty(markdown)) return;

            string[] lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool inCodeBlock = false;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();

                if (trimmed.StartsWith("```"))
                {
                    inCodeBlock = !inCodeBlock;
                    continue;
                }

                if (tb.Inlines.Count > 0)
                {
                    tb.Inlines.Add(new LineBreak());
                }

                if (inCodeBlock)
                {
                    tb.Inlines.Add(new Run(line)
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, tb.FontSize - 1),
                        Foreground = CodeForeground,
                        Background = CodeBackground
                    });
                    continue;
                }

                // Headings (#, ##, ###)
                var headingMatch = Regex.Match(trimmed, @"^(#{1,3})\s+(.+)$");
                if (headingMatch.Success)
                {
                    int level = headingMatch.Groups[1].Value.Length;
                    double size = level == 1 ? tb.FontSize + 3 : (level == 2 ? tb.FontSize + 2 : tb.FontSize + 1);
                    var run = new Run(headingMatch.Groups[2].Value.Trim())
                    {
                        FontWeight = FontWeights.SemiBold,
                        FontSize = size,
                        Foreground = HeadingForeground
                    };
                    tb.Inlines.Add(run);
                    continue;
                }

                // Bullet points (- item or * item)
                var bulletMatch = Regex.Match(line, @"^(\s*)[*\-]\s+(.+)$");
                if (bulletMatch.Success)
                {
                    string indent = bulletMatch.Groups[1].Value.Length >= 2 ? "    " : "";
                    tb.Inlines.Add(new Run(indent + "• "));
                    AppendInlineFormatted(tb, bulletMatch.Groups[2].Value);
                    continue;
                }

                AppendInlineFormatted(tb, line);
            }
        }

        private static void AppendInlineFormatted(TextBlock tb, string text)
        {
            int lastIdx = 0;
            foreach (Match m in InlineTokenRegex.Matches(text))
            {
                if (m.Index > lastIdx)
                {
                    tb.Inlines.Add(new Run(text[lastIdx..m.Index]));
                }

                if (m.Groups["code"].Success)
                {
                    tb.Inlines.Add(new Run(" " + m.Groups["code"].Value + " ")
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, tb.FontSize - 1),
                        Foreground = CodeForeground,
                        Background = CodeBackground
                    });
                }
                else if (m.Groups["bold"].Success)
                {
                    tb.Inlines.Add(new Run(m.Groups["bold"].Value)
                    {
                        FontWeight = FontWeights.Bold
                    });
                }
                else if (m.Groups["italic"].Success)
                {
                    tb.Inlines.Add(new Run(m.Groups["italic"].Value)
                    {
                        FontStyle = FontStyles.Italic
                    });
                }

                lastIdx = m.Index + m.Length;
            }

            if (lastIdx < text.Length)
            {
                tb.Inlines.Add(new Run(text[lastIdx..]));
            }
        }
    }
}
