using System.Windows;
using NetStuff.Infrastructure;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NetStuff.Controls;

/// <summary>Kleiner modaler Dialog für Passwörter (Master-Passwort anlegen/entsperren, Passwort beim Verbinden).</summary>
public static class SecretDialog
{
    public sealed record Result(string Secret, bool Remember);

    /// <param name="confirm">zweites Feld zur Bestätigung (neues Master-Passwort)</param>
    /// <param name="rememberText">null = keine Merken-Option</param>
    public static Result Ask(Window owner, string title, string message, string okText, bool confirm = false, string rememberText = null,
        bool rememberDefault = true, Func<string, string> validate = null)
    {
        var dlg = new Window
        {
            Title = title,
            Owner = owner,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
        };
        dlg.SetResourceReference(Control.BackgroundProperty, "ApplicationBackgroundBrush");
        dlg.SetResourceReference(Control.ForegroundProperty, "TextFillColorPrimaryBrush");

        var panel = new StackPanel { Margin = new Thickness(20) };
        var head = new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        head.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        panel.Children.Add(head);
        if (!string.IsNullOrEmpty(message))
        {
            var msg = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            msg.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            panel.Children.Add(msg);
        }
        var pw1 = new PasswordBox { Height = 32, Margin = new Thickness(0, 0, 0, 8), VerticalContentAlignment = VerticalAlignment.Center };
        panel.Children.Add(pw1);
        PasswordBox pw2 = null;
        if (confirm)
        {
            var lbl = new TextBlock { Text = L.T("Wiederholen"), Margin = new Thickness(0, 0, 0, 4) };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            panel.Children.Add(lbl);
            pw2 = new PasswordBox { Height = 32, Margin = new Thickness(0, 0, 0, 8), VerticalContentAlignment = VerticalAlignment.Center };
            panel.Children.Add(pw2);
        }
        CheckBox remember = null;
        if (rememberText != null)
        {
            remember = new CheckBox { Content = rememberText, IsChecked = rememberDefault, Margin = new Thickness(0, 4, 0, 8) };
            panel.Children.Add(remember);
        }
        var error = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x51, 0x49)), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Wpf.Ui.Controls.Button { Content = L.T("Abbrechen"), MinWidth = 100, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Wpf.Ui.Controls.Button { Content = okText, MinWidth = 100, IsDefault = true, Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        dlg.Content = panel;

        Result result = null;
        ok.Click += (_, _) =>
        {
            var s = pw1.Password;
            string problem = confirm && s != pw2.Password ? L.T("Die beiden Eingaben stimmen nicht überein.") : validate?.Invoke(s);
            if (problem != null)
            {
                error.Text = problem;
                error.Visibility = Visibility.Visible;
                pw1.Focus();
                return;
            }
            result = new Result(s, remember?.IsChecked == true);
            dlg.DialogResult = true;
        };
        dlg.Loaded += (_, _) => { pw1.Focus(); Keyboard.Focus(pw1); };
        dlg.ShowDialog();
        return result;
    }
}
