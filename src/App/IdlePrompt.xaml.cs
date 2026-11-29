using System.Windows;
using TimeTracker.Core;

namespace TimeTracker.App;

public partial class IdlePrompt : Window
{
    private IdleChoice _choice = IdleChoice.Keep;

    private IdlePrompt(Project project, TimeSpan away)
    {
        InitializeComponent();
        var mins = Math.Max(1, (int)Math.Round(away.TotalMinutes));
        Sub.Text = $"Away for {mins} min while tracking {project.Code}. Keep that time on the timesheet?";
    }

    /// <summary>Ask whether to keep the idle span. </summary>
    public static IdleChoice Ask(Project project, TimeSpan away)
    {
        var w = new IdlePrompt(project, away);
        w.ShowDialog();
        return w._choice;
    }

    private void Keep_Click(object sender, RoutedEventArgs e) { _choice = IdleChoice.Keep; Close(); }
    private void DiscardStop_Click(object sender, RoutedEventArgs e) { _choice = IdleChoice.DiscardAndStop; Close(); }
    private void Discard_Click(object sender, RoutedEventArgs e) { _choice = IdleChoice.Discard; Close(); }
}

public enum IdleChoice { Keep, Discard, DiscardAndStop }
