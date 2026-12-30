using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff;

/// <summary>Befehlszeile (Strg+K): „ping fritzbox“, „zertifikat it-stuff.at“ … Die Auswertung liegt in <see cref="CommandLine"/>.</summary>
public partial class CommandWindow : Window
{
    private readonly IReadOnlyDictionary<string, string> _tools;
    private readonly IReadOnlyList<NamedTarget> _targets = CommandLine.LoadTargets();
    private bool _closing;
    private CancellationTokenSource _listening;
    private bool _settingText;

    /// <summary>Gewählter Befehl – das Hauptfenster führt ihn aus, nachdem dieses Fenster zu ist.</summary>
    public AppCommand Selected { get; private set; }

    public CommandWindow(Window owner, IReadOnlyDictionary<string, string> tools, string text = "")
    {
        InitializeComponent();
        LUi.Attach(this);
        Owner = owner;
        _tools = tools;
        var origin = owner.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(owner);
        Left = origin.X / dpi.DpiScaleX + (owner.ActualWidth - Width) / 2;
        Top = origin.Y / dpi.DpiScaleY + 90;
        InputBox.Text = text;
        InputBox.CaretIndex = text.Length;
        Refresh();
        Loaded += (_, _) => InputBox.Focus();
        Closing += (_, _) => { _closing = true; _listening?.Cancel(); };
        MicButton.Visibility = SpeechInput.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
        // Klick daneben schließt – nicht in Testläufen, dort ist das Fenster nie sicher im Vordergrund
        Deactivated += (_, _) => { if (!_closing && !App.Headless) Close(); };
    }

    private void Refresh()
    {
        var recent = HistoryStore.Favorites.Take(3).Select(f => (f.Tool, f.Target)).Concat(HistoryStore.History.Take(20).Select(h => (h.Tool, h.Target)));
        var commands = CommandLine.Suggest(InputBox.Text, _tools, _targets, recent);
        List.ItemsSource = commands;
        List.SelectedIndex = commands.Count > 0 ? 0 : -1;
        EmptyText.Visibility = commands.Count > 0 || SpeechText.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_tools == null) return;
        if (!_settingText)
        {
            _listening?.Cancel();   // wer tippt, will nicht mehr sprechen
            SpeechText.Visibility = Visibility.Collapsed;
        }
        Refresh();
    }

    /* ------------------------------------------------------------------ Sprachsteuerung */

    private void Mic_Click(object sender, RoutedEventArgs e) => ToggleListening();

    /// <summary>Zuhören beginnen; läuft es schon, abbrechen. Der Befehl wird nur eingetragen – gestartet wird er mit Enter.</summary>
    public async void ToggleListening()
    {
        if (_listening != null) { _listening.Cancel(); return; }
        if (!SpeechInput.IsAvailable) return;
        using var cts = _listening = new CancellationTokenSource();
        SetText("");
        ShowSpeech(L.T("Ich höre zu … zum Beispiel „ping fritzbox“"));
        MicGlyph.Foreground = new SolidColorBrush(Palette.Bad);
        try
        {
            var vocabulary = SpeechInput.Vocabulary(_tools, _targets);
            var (text, message) = await SpeechInput.ListenAsync(vocabulary, p => Dispatcher.BeginInvoke(() => { if (_listening == cts && !cts.IsCancellationRequested) SetText(p); }), cts.Token);
            if (_closing) return;
            if (text == null) { SpeechText.Visibility = Visibility.Collapsed; return; }
            SetText(text);
            ShowSpeech(List.Items.Count > 0 || text == "" ? message : "");
        }
        finally
        {
            _listening = null;
            MicGlyph.ClearValue(TextBlock.ForegroundProperty);
            if (!_closing) InputBox.Focus();
        }
    }

    private void SetText(string text)
    {
        _settingText = true;
        InputBox.Text = text;
        InputBox.CaretIndex = text.Length;
        _settingText = false;
    }

    private void ShowSpeech(string text)
    {
        SpeechText.Text = text;
        SpeechText.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Visibility = List.Items.Count > 0 || text != "" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.K when Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift): ToggleListening(); break;
            case Key.Escape: Close(); break;
            case Key.Enter: Choose(); break;
            case Key.Down when List.Items.Count > 0: Select(List.SelectedIndex + 1); break;
            case Key.Up when List.Items.Count > 0: Select(List.SelectedIndex - 1); break;
            default: return;
        }
        e.Handled = true;

        void Select(int i)
        {
            List.SelectedIndex = Math.Clamp(i, 0, List.Items.Count - 1);
            List.ScrollIntoView(List.SelectedItem);
        }
    }

    private void List_Click(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is AppCommand) Choose();
    }

    internal void Choose()
    {
        if (List.SelectedItem is not AppCommand c) return;
        Selected = c;
        Close();
    }
}
