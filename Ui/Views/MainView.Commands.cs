using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetStuff.Services;
using NetStuff.Ui.Infrastructure;

namespace NetStuff.Ui.Views;

/// <summary>Befehlszeile (⌘K bzw. Strg+K oder Knopf in der Werkzeugleiste): „ping fritzbox“, „zertifikat it-stuff.at“ …</summary>
public partial class MainView
{
    private IReadOnlyList<NamedTarget> _commandTargets = [];
    private CancellationTokenSource _listening;
    private bool _settingCommand;

    private void InitCommands()
    {
        ToolTip.SetTip(CommandButton, L.T("Befehl eingeben") + (OperatingSystem.IsMacOS() ? " (⌘K)" : OperatingSystem.IsIOS() ? "" : L.T(" (Strg+K)")));
        CommandBox.TextChanged += (_, _) => RefreshCommands();
        // Nur echte Eingaben brechen das Zuhören ab: TextChanged kommt in Avalonia verzögert, daher am Text erkennen
        CommandBox.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty || _settingCommand) return;
            _listening?.Cancel();
            ShowSpeech("");
        };
        ToolTip.SetTip(MicButton, L.T("Befehl sprechen") + (OperatingSystem.IsMacOS() ? " (⌘⇧K)" : OperatingSystem.IsIOS() ? "" : L.T(" (Strg+Umschalt+K)")));
        // Tunnel: Pfeiltasten und Enter gehen an die Liste, der Cursor bleibt im Textfeld
        CommandBox.AddHandler(KeyDownEvent, CommandBox_KeyDown, RoutingStrategies.Tunnel);
        CommandList.Tapped += (_, _) => RunSelectedCommand();
        AddHandler(KeyDownEvent, OnCommandShortcut, RoutingStrategies.Tunnel);
    }

    private void OnCommandShortcut(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.K) return;
        var command = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.KeyModifiers == (command | KeyModifiers.Shift) && SpeechInput.IsAvailable)
        {
            e.Handled = true;
            if (!CommandLayer.IsVisible) OpenCommands();
            if (CommandLayer.IsVisible) ToggleListening();
            return;
        }
        bool shortcut = e.KeyModifiers == command;
        // Strg+K gehört im SSH-Terminal der Shell (Zeile bis zum Ende löschen)
        if (!shortcut || (e.KeyModifiers == KeyModifiers.Control && e.Source is Controls.TerminalView)) return;
        e.Handled = true;
        OpenCommands();
    }

    private void Command_Click(object sender, RoutedEventArgs e) => OpenCommands();

    public void OpenCommands(string text = "")
    {
        if (_confirm != null) return;   // offene Rückfrage zuerst beantworten
        CloseSheet();
        _commandTargets = CommandLine.LoadTargets();
        CommandCard.Margin = _compact ? new(10, 10, 10, 10) : new(24, 70, 24, 24);
        CommandLayer.IsVisible = true;
        MicButton.IsVisible = SpeechInput.IsAvailable;
        SetCommand(text);
        ShowSpeech("");
        RefreshCommands();
        Dispatcher.UIThread.Post(() => CommandBox.Focus());
    }

    private void CloseCommands()
    {
        _listening?.Cancel();
        CommandLayer.IsVisible = false;
    }

    /* ------------------------------------------------------------------ Sprachsteuerung */

    private void Mic_Click(object sender, RoutedEventArgs e) => ToggleListening();

    /// <summary>Zuhören beginnen; läuft es schon, abbrechen. Der Befehl wird nur eingetragen – gestartet wird er mit Enter oder Antippen.</summary>
    public async void ToggleListening()
    {
        if (_listening != null) { _listening.Cancel(); return; }
        if (!SpeechInput.IsAvailable) return;
        using var cts = _listening = new CancellationTokenSource();
        SetCommand("");
        ShowSpeech(L.T("Ich höre zu … zum Beispiel „ping fritzbox“"));
        MicIcon.Foreground = new SolidColorBrush(Palette.Bad);
        try
        {
            var tools = Tools.Visible.Where(t => t.Create != null).ToDictionary(t => t.Key, t => t.Title);
            var (text, message) = await SpeechInput.ListenAsync(SpeechInput.Vocabulary(tools, _commandTargets),
                p => Dispatcher.UIThread.Post(() => { if (_listening == cts && !cts.IsCancellationRequested) SetCommand(p); }), cts.Token);
            if (text == null) { ShowSpeech(""); return; }
            SetCommand(text);
            RefreshCommands();
            ShowSpeech(CommandList.ItemCount > 0 || text == "" ? message : "");
        }
        finally
        {
            _listening = null;
            MicIcon.ClearValue(Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty);
            // am iPhone nicht fokussieren: die Bildschirmtastatur würde die Vorschläge verdecken
            if (CommandLayer.IsVisible && !OperatingSystem.IsIOS()) CommandBox.Focus();
        }
    }

    private void SetCommand(string text)
    {
        _settingCommand = true;
        CommandBox.Text = text;
        CommandBox.CaretIndex = text.Length;
        _settingCommand = false;
    }

    private void ShowSpeech(string text)
    {
        SpeechText.Text = text;
        SpeechText.IsVisible = text != "";
        CommandEmpty.IsVisible = CommandList.ItemCount == 0 && text == "";
    }

    private void RefreshCommands()
    {
        var tools = Tools.Visible.Where(t => t.Create != null).ToDictionary(t => t.Key, t => t.Title);
        var recent = HistoryStore.Favorites.Take(3).Select(f => (f.Tool, f.Target)).Concat(HistoryStore.History.Take(20).Select(h => (h.Tool, h.Target)));
        CommandList.Items.Clear();
        foreach (var c in CommandLine.Suggest(CommandBox.Text, tools, _commandTargets, recent))
        {
            var panel = new StackPanel { Spacing = 1 };
            panel.Children.Add(new TextBlock { Text = c.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(new TextBlock { Text = c.Detail, Classes = { "Status" }, Margin = new(0), TextTrimming = TextTrimming.CharacterEllipsis });
            var entry = new ListBoxItem { Content = panel, Tag = c, Padding = new(14, 7) };
            Avalonia.Automation.AutomationProperties.SetName(entry, $"{c.Title}, {c.Detail}");
            CommandList.Items.Add(entry);
        }
        CommandList.SelectedIndex = CommandList.ItemCount > 0 ? 0 : -1;
        CommandEmpty.IsVisible = CommandList.ItemCount == 0 && !SpeechText.IsVisible;
    }

    private void CommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: CloseCommands(); break;
            case Key.Enter: RunSelectedCommand(); break;
            case Key.Down when CommandList.ItemCount > 0: Select(CommandList.SelectedIndex + 1); break;
            case Key.Up when CommandList.ItemCount > 0: Select(CommandList.SelectedIndex - 1); break;
            default: return;
        }
        e.Handled = true;

        void Select(int i)
        {
            CommandList.SelectedIndex = Math.Clamp(i, 0, CommandList.ItemCount - 1);
            CommandList.ScrollIntoView(CommandList.SelectedIndex);
        }
    }

    private void RunSelectedCommand()
    {
        if (CommandList.SelectedItem is not ListBoxItem { Tag: AppCommand c }) return;
        CloseCommands();
        Execute(c);
    }

    private void Execute(AppCommand c)
    {
        switch (c.Action)
        {
            case CommandAction.Report: AddToReport(); break;
            case CommandAction.Stop:
                var stop = CurrentView?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "StopButton" && b.IsEffectivelyEnabled);
                if (stop == null) ShowInfo("Hier läuft gerade kein Test.");
                else stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
            default: Open(c.Tool, string.IsNullOrEmpty(c.Target) ? null : c.Target, c.Run); break;
        }
    }

    private void CommandBackdrop_Pressed(object sender, PointerPressedEventArgs e) => CloseCommands();
    private void CommandCard_Pressed(object sender, PointerPressedEventArgs e) => e.Handled = true;
}
