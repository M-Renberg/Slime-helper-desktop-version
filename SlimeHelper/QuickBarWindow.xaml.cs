using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SlimeHelper
{
    public enum QuickBarActionKind
    {
        Ask,
        Note,
        Remind,
        Screen,
        Brief,
        Skill
    }

    public sealed record QuickBarParsedCommand(QuickBarActionKind Kind, string Payload);

    public partial class QuickBarWindow : Window
    {
        private readonly MainWindow _mainWindow;
        private DesktopCapturedContext? _capturedContext;
        private bool _isRunning;
        private string _lastReply = "";

        public QuickBarWindow(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            ApplyTheme(_mainWindow.GetActiveThemePalette());
        }

        public void ApplyTheme(SlimeThemePalette theme)
        {
            if (RootBorder != null)
            {
                RootBorder.Background = MainWindow.BrushFromHex(theme.WindowBgHex, System.Windows.Media.Brushes.Black);
                RootBorder.BorderBrush = MainWindow.BrushFromHex(theme.BorderHex, System.Windows.Media.Brushes.Gray);
            }
            if (ReplyPanel != null)
            {
                ReplyPanel.Background = MainWindow.BrushFromHex(theme.PanelBgHex, System.Windows.Media.Brushes.Black);
                ReplyPanel.BorderBrush = MainWindow.BrushFromHex(theme.BorderHex, System.Windows.Media.Brushes.Gray);
            }
            if (ContextChipBorder != null)
            {
                ContextChipBorder.Background = MainWindow.BrushFromHex(theme.PanelBgHex, System.Windows.Media.Brushes.Black);
                ContextChipBorder.BorderBrush = MainWindow.BrushFromHex(theme.BorderHex, System.Windows.Media.Brushes.Gray);
            }
            if (QueryBox != null)
            {
                QueryBox.Foreground = MainWindow.BrushFromHex(theme.TextPrimaryHex, System.Windows.Media.Brushes.White);
                QueryBox.CaretBrush = MainWindow.BrushFromHex(theme.AccentHex, System.Windows.Media.Brushes.MediumSeaGreen);
            }
            if (ReplyText != null)
            {
                ReplyText.Foreground = MainWindow.BrushFromHex(theme.TextPrimaryHex, System.Windows.Media.Brushes.White);
            }
            if (ContinueInChatBtn != null)
            {
                ContinueInChatBtn.Background = MainWindow.BrushFromHex(theme.AccentHex, System.Windows.Media.Brushes.MediumSeaGreen);
            }
        }

        /// <summary>
        /// Parses Quick Command Bar slash prefixes (/ask, /note, /remind, /screen, /brief, /skill).
        /// </summary>
        public static QuickBarParsedCommand ParseInput(string? rawInput)
        {
            string text = (rawInput ?? "").Trim();
            if (text.StartsWith("/note", StringComparison.OrdinalIgnoreCase))
                return new QuickBarParsedCommand(QuickBarActionKind.Note, text[5..].Trim());
            if (text.StartsWith("/remind", StringComparison.OrdinalIgnoreCase))
                return new QuickBarParsedCommand(QuickBarActionKind.Remind, text[7..].Trim());
            if (text.StartsWith("/screen", StringComparison.OrdinalIgnoreCase))
                return new QuickBarParsedCommand(QuickBarActionKind.Screen, text[7..].Trim());
            if (text.StartsWith("/brief", StringComparison.OrdinalIgnoreCase))
                return new QuickBarParsedCommand(QuickBarActionKind.Brief, text[6..].Trim());
            if (text.StartsWith("/skill", StringComparison.OrdinalIgnoreCase))
                return new QuickBarParsedCommand(QuickBarActionKind.Skill, text[6..].Trim());
            if (text.StartsWith("/ask", StringComparison.OrdinalIgnoreCase))
                return new QuickBarParsedCommand(QuickBarActionKind.Ask, text[4..].Trim());

            return new QuickBarParsedCommand(QuickBarActionKind.Ask, text);
        }

        public void OpenWithContext(DesktopCapturedContext? context, string hotkeyLabel)
        {
            _capturedContext = context;
            _lastReply = "";
            _isRunning = false;

            HotkeyBadge.Text = string.IsNullOrWhiteSpace(hotkeyLabel) ? "Esc" : $"{hotkeyLabel} · Esc";
            QueryBox.Text = "";
            ReplyPanel.Visibility = Visibility.Collapsed;
            ReplyText.Text = "";

            string chip = DesktopContextCapture.FormatContextChip(context);
            if (!string.IsNullOrWhiteSpace(chip))
            {
                ContextChipText.Text = chip;
                ContextChipBorder.Visibility = Visibility.Visible;
            }
            else
            {
                ContextChipBorder.Visibility = Visibility.Collapsed;
            }

            PositionUpperCenter();
            Show();
            Activate();
            QueryBox.Focus();
        }

        private void PositionUpperCenter()
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Left + (workArea.Width - Width) / 2.0;
            Top = workArea.Top + Math.Max(48, workArea.Height * 0.16);
        }

        private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            PlaceholderText.Visibility = string.IsNullOrEmpty(QueryBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Hide();
            }
        }

        private void Window_Deactivated(object? sender, EventArgs e)
        {
            // Keep open while an answer is actively running so the user doesn't lose the result on an accidental click
            if (!_isRunning && IsVisible)
            {
                Hide();
            }
        }

        private void ClearContextBtn_Click(object sender, RoutedEventArgs e)
        {
            _capturedContext = null;
            ContextChipBorder.Visibility = Visibility.Collapsed;
            QueryBox.Focus();
        }

        private void QuickPill_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string prefix)
            {
                if (prefix == "/brief")
                {
                    QueryBox.Text = "/brief";
                    ExecuteQuery();
                    return;
                }

                QueryBox.Text = prefix;
                QueryBox.CaretIndex = QueryBox.Text.Length;
                QueryBox.Focus();
            }
        }

        private void QueryBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ExecuteQuery();
            }
        }

        private void ExecuteQuery()
        {
            if (_isRunning) return;
            string raw = QueryBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(raw)) return;

            var parsed = ParseInput(raw);
            _isRunning = true;
            ReplyPanel.Visibility = Visibility.Visible;
            ReplyText.Text = "Thinking...";

            _mainWindow.ExecuteQuickBarCommand(
                parsed,
                _capturedContext,
                onStatusOrChunk: text => Dispatcher.InvokeAsync(() =>
                {
                    ReplyPanel.Visibility = Visibility.Visible;
                    ReplyText.Text = text;
                }),
                onCompleted: finalText => Dispatcher.InvokeAsync(() =>
                {
                    _isRunning = false;
                    _lastReply = finalText;
                    ReplyPanel.Visibility = Visibility.Visible;
                    ReplyText.Text = string.IsNullOrWhiteSpace(finalText) ? "(Done)" : finalText;
                }));
        }

        private void CopyReplyBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_lastReply))
            {
                try { Clipboard.SetText(_lastReply); } catch { }
            }
        }

        private void ContinueInChatBtn_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            _mainWindow.OpenOrFocusChatWindow();
        }
    }
}
