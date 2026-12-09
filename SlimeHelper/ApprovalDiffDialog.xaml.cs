using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace SlimeHelper
{
    public partial class ApprovalDiffDialog : Window
    {
        private sealed class DiffRowVm
        {
            public string LineNumbers { get; init; } = "";
            public string Prefix { get; init; } = "";
            public string Text { get; init; } = "";
            public Brush RowBackground { get; init; } = Brushes.Transparent;
            public Brush TextBrush { get; init; } = Brushes.White;
        }

        private static readonly Brush AddedBg = new SolidColorBrush(Color.FromRgb(22, 51, 34));
        private static readonly Brush AddedFg = new SolidColorBrush(Color.FromRgb(110, 231, 183));
        private static readonly Brush RemovedBg = new SolidColorBrush(Color.FromRgb(59, 25, 32));
        private static readonly Brush RemovedFg = new SolidColorBrush(Color.FromRgb(252, 165, 165));
        private static readonly Brush ContextFg = new SolidColorBrush(Color.FromRgb(176, 184, 206));
        private static readonly Brush SepBg = new SolidColorBrush(Color.FromRgb(28, 32, 48));

        public ApprovalDiffDialog(string title, string details, FileDiffResult? diff = null)
        {
            InitializeComponent();

            Title = title;
            TitleText.Text = title;
            DetailsTextBox.Text = details ?? "";

            if (diff != null && diff.Lines.Count > 0)
            {
                SubtitleText.Text = $"Proposed file changes in {diff.FilePath}";
                DiffBadge.Visibility = Visibility.Visible;
                DiffBadgeText.Text = diff.SummaryBadge;
                DiffCard.Visibility = Visibility.Visible;
                DetailsCard.MaxHeight = 100;

                DiffLinesControl.ItemsSource = diff.Lines.Select(l => new DiffRowVm
                {
                    LineNumbers = l.LineNumberDisplay,
                    Prefix = l.Prefix,
                    Text = l.Text,
                    RowBackground = l.Kind switch
                    {
                        DiffLineKind.Added => AddedBg,
                        DiffLineKind.Removed => RemovedBg,
                        DiffLineKind.HunkSeparator => SepBg,
                        _ => Brushes.Transparent
                    },
                    TextBrush = l.Kind switch
                    {
                        DiffLineKind.Added => AddedFg,
                        DiffLineKind.Removed => RemovedFg,
                        _ => ContextFg
                    }
                }).ToList();
            }
            else
            {
                DetailsCard.MaxHeight = 320;
                Height = 360;
            }
        }

        private void Approve_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void Decline_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        public static bool ShowApproval(string title, string details, FileDiffResult? diff = null)
        {
            var dlg = new ApprovalDiffDialog(title, details, diff);
            return dlg.ShowDialog() == true;
        }
    }
}
