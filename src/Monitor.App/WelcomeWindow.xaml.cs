using System.Diagnostics;
using System.Windows;

namespace PcHeatMonitor.App;

/// <summary>First run: what it does, that it's read-only and private, the service, PawnIO, and the tray tip.</summary>
public partial class WelcomeWindow : Window
{
    public WelcomeWindow()
    {
        InitializeComponent();
        Ui.ScreenFit.Apply(this);
        DarkTitleBar.Apply(this);
    }

    /// <summary>Opens the PawnIO project page in the browser (the user's action; nothing is downloaded by the app).</summary>
    private void PawnIO_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true });

    private void LearnMore_Click(object sender, RoutedEventArgs e) => Ui.WebLinks.Open(Ui.WebLink.Website);

    private void Start_Click(object sender, RoutedEventArgs e) => Close();
}
