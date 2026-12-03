using System.Windows;
using System.Windows.Input;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

/// <summary>Vollständiger Blacklist-Check (IP, Domain, E-Mail-Adresse) – Logik in <see cref="BlacklistChecker"/>.</summary>
public partial class BlacklistPage : ToolPage
{
    private PanelCheckSink _sink;

    public BlacklistPage()
    {
        InitializeComponent();
    }

    public override void OnNavigatedTo(object parameter)
    {
        if (parameter is string s) TargetBox.Text = s;
    }

    private void TargetBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Check_Click(sender, e);
    }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (BlacklistChecker.ParseTarget(TargetBox.Text) == null || !CheckButton.IsEnabled) return;
        CheckButton.IsEnabled = false;
        _sink = new PanelCheckSink(ResultsPanel);
        try
        {
            var summary = await BlacklistChecker.CheckAsync(TargetBox.Text, _sink);
            _sink.Finish();
            _sink.Insert(summary);
        }
        catch (Exception ex) { _sink.Error(NetUtil.ErrorText(ex)); }
        finally
        {
            _sink.Finish();
            CheckButton.IsEnabled = true;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyText(_sink?.Text.ToString());
}
