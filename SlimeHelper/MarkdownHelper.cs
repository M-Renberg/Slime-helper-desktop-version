using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace SlimeHelper
{
    /// <summary>
    /// Lightweight zero-dependency WPF Markdown renderer for both TextBlock and selectable RichTextBox.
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
            string markdown = e.NewValue as string ?? "";

            if (d is RichTextBox rtb)
            {
                EnsureMouseWheelForwarding(rtb);
                RenderMarkdownToRichTextBox(rtb, markdown);
            }
            else if (d is TextBlock tb)
            {
                tb.Inlines.Clear();
                PopulateInlines(tb.Inlines, markdown, tb.FontSize);
            }
        }

        private static void EnsureMouseWheelForwarding(RichTextBox rtb)
        {
            rtb.PreviewMouseWheel -= ForwardMouseWheelToParent;
            rtb.PreviewMouseWheel += ForwardMouseWheelToParent;
        }

        private static void ForwardMouseWheelToParent(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || sender is not UIElement el) return;
            e.Handled = true;
            var parentEvent = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            (VisualTreeHelper.GetParent(el) as UIElement)?.RaiseEvent(parentEvent);
        }

        private static void RenderMarkdownToRichTextBox(RichTextBox rtb, string markdown)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(0),
                FontFamily = rtb.FontFamily,
                FontSize = rtb.FontSize
            };
            // Bind FlowDocument.Foreground dynamically to RichTextBox.Foreground so XAML binding order never leaves black text
            doc.SetBinding(FlowDocument.ForegroundProperty, new System.Windows.Data.Binding(nameof(Control.Foreground))
            {
                Source = rtb
            });

            var para = new Paragraph { Margin = new Thickness(0) };
            PopulateInlines(para.Inlines, markdown, rtb.FontSize);
            doc.Blocks.Add(para);
            rtb.Document = doc;
        }

        private static void PopulateInlines(InlineCollection inlines, string markdown, double baseFontSize)
        {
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

                if (inlines.Count > 0)
                {
                    inlines.Add(new LineBreak());
                }

                if (inCodeBlock)
                {
                    inlines.Add(new Run(line)
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, baseFontSize - 1),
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
                    double size = level == 1 ? baseFontSize + 3 : (level == 2 ? baseFontSize + 2 : baseFontSize + 1);
                    inlines.Add(new Run(headingMatch.Groups[2].Value.Trim())
                    {
                        FontWeight = FontWeights.SemiBold,
                        FontSize = size,
                        Foreground = HeadingForeground
                    });
                    continue;
                }

                // Bullet points (- item or * item)
                var bulletMatch = Regex.Match(line, @"^(\s*)[*\-]\s+(.+)$");
                if (bulletMatch.Success)
                {
                    string indent = bulletMatch.Groups[1].Value.Length >= 2 ? "    " : "";
                    inlines.Add(new Run(indent + "• "));
                    AppendInlineFormatted(inlines, bulletMatch.Groups[2].Value, baseFontSize);
                    continue;
                }

                AppendInlineFormatted(inlines, line, baseFontSize);
            }
        }

        private static void AppendInlineFormatted(InlineCollection inlines, string text, double baseFontSize)
        {
            int lastIdx = 0;
            foreach (Match m in InlineTokenRegex.Matches(text))
            {
                if (m.Index > lastIdx)
                {
                    inlines.Add(new Run(text[lastIdx..m.Index]));
                }

                if (m.Groups["code"].Success)
                {
                    inlines.Add(new Run(" " + m.Groups["code"].Value + " ")
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11, baseFontSize - 1),
                        Foreground = CodeForeground,
                        Background = CodeBackground
                    });
                }
                else if (m.Groups["bold"].Success)
                {
                    inlines.Add(new Run(m.Groups["bold"].Value)
                    {
                        FontWeight = FontWeights.Bold
                    });
                }
                else if (m.Groups["italic"].Success)
                {
                    inlines.Add(new Run(m.Groups["italic"].Value)
                    {
                        FontStyle = FontStyles.Italic
                    });
                }

                lastIdx = m.Index + m.Length;
            }

            if (lastIdx < text.Length)
            {
                inlines.Add(new Run(text[lastIdx..]));
            }
        }
    }
}
