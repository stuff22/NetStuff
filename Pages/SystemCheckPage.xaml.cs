using System.Windows;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

/// <summary>PC-System-Check – Logik in <see cref="SystemChecker"/>.</summary>
public partial class SystemCheckPage : ToolPage
{
    private PanelCheckSink _sink;

    public SystemCheckPage()
    {
        InitializeComponent();
    }

    public override string PrimaryTarget => Environment.MachineName;
    public override void SetPrimaryTarget(string value) { }

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (!StartButton.IsEnabled) return;
        StartButton.IsEnabled = false;
        _sink = new PanelCheckSink(ResultsPanel);
        try
        {
            var summary = await SystemChecker.CheckAsync(_sink);
            _sink.Finish();
            _sink.Insert(summary);
        }
        catch (Exception ex) { _sink.Error(NetUtil.ErrorText(ex)); }
        finally
        {
            _sink.Finish();
            StartButton.IsEnabled = true;
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyText(_sink?.Text.ToString());
}
