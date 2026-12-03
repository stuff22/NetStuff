using NetStuff.Services;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>„Neues“: Changelog mit Erklärungen – Inhalt aus <see cref="Changelog"/>.</summary>
public partial class NewsView : ToolView
{
    public NewsView()
    {
        InitializeComponent();
        var sink = new PanelCheckSink(ResultsPanel);
        foreach (var s in Changelog.Sections()) sink.Add(s);
        sink.Finish();
    }

    public override bool IsTool => false;
    public override string PrimaryTarget => "";
}
