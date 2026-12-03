using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Pages;

/// <summary>„Neues“: Changelog mit Erklärungen – Inhalt aus <see cref="Changelog"/>.</summary>
public partial class NewsPage : ToolPage
{
    public NewsPage()
    {
        InitializeComponent();
        var sink = new PanelCheckSink(ResultsPanel);
        foreach (var s in Changelog.Sections()) sink.Add(s);
        sink.Finish();
    }

    public override string PrimaryTarget => "";
}
