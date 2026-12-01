using System.Text;
using NetStuff.Infrastructure;
using NetStuff.Services.Terminal;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace NetStuff.Services.Ssh;

/// <summary>Angaben zum Host-Schlüssel für die Rückfrage beim ersten Verbinden bzw. bei geändertem Schlüssel.</summary>
public sealed record SshHostKeyPrompt(string Host, int Port, string KeyType, string Fingerprint, SshStore.HostKeyStatus Status, string PreviousFingerprint);

/// <summary>
/// Eine interaktive SSH-Sitzung: Verbindung (Passwort, Tastatur-interaktiv oder Schlüssel), Shell mit
/// xterm-256color, Datenfluss in den <see cref="TerminalEmulator"/> und zurück, Größenänderung, Keepalive.
/// </summary>
public sealed class SshSession : IDisposable
{
    private SshClient _client;
    private ShellStream _shell;
    private CancellationTokenSource _cts;
    private readonly object _sendLock = new();

    public SshHost Host { get; }
    public TerminalEmulator Terminal { get; }
    public bool IsConnected => _client?.IsConnected == true && _shell != null;

    /// <summary>Verbindung beendet (Text = Grund; leer = vom Server ordnungsgemäß geschlossen).</summary>
    public event Action<string> Closed;

    /// <summary>Rückfrage zum Host-Schlüssel (läuft im Hintergrund-Thread; die Oberfläche muss selbst in den UI-Thread wechseln).</summary>
    public Func<SshHostKeyPrompt, bool> ConfirmHostKey { get; set; }

    /// <summary>Fehlendes Geheimnis erfragen (Passwort bzw. Passphrase); null = abgebrochen. Hintergrund-Thread.</summary>
    public Func<string, string> AskSecret { get; set; }

    public SshSession(SshHost host, int cols = 80, int rows = 24)
    {
        Host = host;
        Terminal = new TerminalEmulator(cols, rows);
        Terminal.Response += Send;
    }

    public Task ConnectAsync(CancellationToken ct = default) => Task.Run(() => Connect(ct), ct);

    private void Connect(CancellationToken ct)
    {
        var h = Host;
        if (string.IsNullOrWhiteSpace(h.Host)) throw new ArgumentException(L.T("Kein Host angegeben."));
        var user = string.IsNullOrWhiteSpace(h.User) ? AskSecret?.Invoke(L.T("Benutzername")) : h.User;
        if (string.IsNullOrEmpty(user)) throw new OperationCanceledException();
        int port = h.Port is > 0 and < 65536 ? h.Port : 22;

        var methods = new List<AuthenticationMethod>();
        if (h.Auth == SshAuth.Key)
        {
            var keyText = SshVault.Unprotect(h.PrivateKey);
            var pass = string.IsNullOrEmpty(h.KeyPassphrase) ? null : SshVault.Unprotect(h.KeyPassphrase);
            PrivateKeyFile key;
            try { key = LoadKey(keyText, pass); }
            catch (SshPassPhraseNullOrEmptyException)
            {
                pass = AskSecret?.Invoke(L.T("Passphrase für den privaten Schlüssel")) ?? throw new OperationCanceledException();
                key = LoadKey(keyText, pass);
            }
            methods.Add(new PrivateKeyAuthenticationMethod(user, key));
        }
        else
        {
            // Passwort erst erfragen, wenn der Server sich ausgewiesen hat (nie ein Passwort an einen unbestätigten Host)
            if (string.IsNullOrEmpty(h.Password)) VerifyHostKeyFirst(h.Host.Trim(), port, user, ct);
            var password = string.IsNullOrEmpty(h.Password) ? AskSecret?.Invoke(L.F("Passwort für {0}", user + "@" + h.Host)) : SshVault.Unprotect(h.Password);
            if (password == null) throw new OperationCanceledException();
            methods.Add(new PasswordAuthenticationMethod(user, password));
            // Viele Server (z. B. mit PAM/2FA) erlauben nur „keyboard-interactive“ – Passwortabfragen damit beantworten
            var kbd = new KeyboardInteractiveAuthenticationMethod(user);
            kbd.AuthenticationPrompt += (_, e) =>
            {
                foreach (var p in e.Prompts)
                    p.Response = p.Request.Contains("assword", StringComparison.OrdinalIgnoreCase) ? password : AskSecret?.Invoke(p.Request.Trim()) ?? "";
            };
            methods.Add(kbd);
        }

        var info = new Renci.SshNet.ConnectionInfo(h.Host.Trim(), port, user, methods.ToArray()) { Timeout = TimeSpan.FromSeconds(15) };
        _client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        _client.HostKeyReceived += (_, e) => e.CanTrust = CheckHostKey(h.Host.Trim(), port, e);
        _client.ErrorOccurred += (_, e) => Close(NetUtil.ErrorText(e.Exception));
        ct.ThrowIfCancellationRequested();
        try { _client.Connect(); }
        catch (SshConnectionException ex) when (ex.DisconnectReason == Renci.SshNet.Messages.Transport.DisconnectReason.HostKeyNotVerifiable)
        {
            throw new InvalidOperationException(L.T("Verbindung abgebrochen: Der Host-Schlüssel wurde nicht bestätigt."));
        }
        catch (SshAuthenticationException)
        {
            throw new InvalidOperationException(L.T("Anmeldung fehlgeschlagen – Benutzername, Passwort oder Schlüssel prüfen."));
        }

        var modes = new Dictionary<TerminalModes, uint> { [TerminalModes.ECHO] = 1, [TerminalModes.IUTF8] = 1 };
        _shell = _client.CreateShellStream("xterm-256color", (uint)Terminal.Cols, (uint)Terminal.Rows, 0, 0, 1 << 16, modes);
        _shell.Closed += (_, _) => Close("");
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => ReadLoopAsync(_cts.Token));
        if (!string.IsNullOrWhiteSpace(h.StartCommand)) Send(h.StartCommand.Trim() + "\r");
    }

    /// <summary>
    /// Kurze Vorab-Verbindung nur bis zum Schlüsselaustausch (Anmeldung „none“): prüft bzw. erfragt den Host-Schlüssel,
    /// bevor der Nutzer ein Passwort eintippt. Die eigentliche Verbindung kennt den Schlüssel danach schon.
    /// </summary>
    private void VerifyHostKeyFirst(string host, int port, string user, CancellationToken ct)
    {
        bool accepted = false;
        var info = new Renci.SshNet.ConnectionInfo(host, port, user, new NoneAuthenticationMethod(user)) { Timeout = TimeSpan.FromSeconds(15) };
        using var probe = new SshClient(info);
        probe.HostKeyReceived += (_, e) => e.CanTrust = accepted = CheckHostKey(host, port, e);
        ct.ThrowIfCancellationRequested();
        try { probe.Connect(); }
        catch (SshAuthenticationException) { /* erwartet: „none“ wird abgelehnt */ }
        catch (SshConnectionException) when (!accepted)
        {
            throw new InvalidOperationException(L.T("Verbindung abgebrochen: Der Host-Schlüssel wurde nicht bestätigt."));
        }
        catch (SshConnectionException) { /* Server trennt nach „none“ – Schlüssel ist trotzdem geprüft */ }
        finally { try { if (probe.IsConnected) probe.Disconnect(); } catch { } }
        if (!accepted) throw new InvalidOperationException(L.T("Verbindung abgebrochen: Der Host-Schlüssel wurde nicht bestätigt."));
    }

    private static PrivateKeyFile LoadKey(string text, string passphrase)
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(text.Trim() + "\n"));
        return string.IsNullOrEmpty(passphrase) ? new PrivateKeyFile(ms) : new PrivateKeyFile(ms, passphrase);
    }

    private bool CheckHostKey(string host, int port, HostKeyEventArgs e)
    {
        var fp = e.FingerPrintSHA256;
        var (status, previous) = SshStore.CheckHostKey(host, port, e.HostKeyName, fp);
        if (status == SshStore.HostKeyStatus.Known) return true;
        var ok = ConfirmHostKey?.Invoke(new SshHostKeyPrompt(host, port, e.HostKeyName, fp, status, previous?.Fingerprint)) == true;
        if (ok) SshStore.TrustHostKey(host, port, e.HostKeyName, fp);
        return ok;
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        var buf = new byte[32768];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await _shell.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false);
                if (n <= 0) break;
                Terminal.Feed(buf, 0, n);
            }
            Close("");
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { Close(""); }
        catch (Exception ex) { Close(NetUtil.ErrorText(ex)); }
    }

    public void Send(string text)
    {
        if (string.IsNullOrEmpty(text) || _shell == null) return;
        try
        {
            lock (_sendLock)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                _shell.Write(bytes, 0, bytes.Length);
                _shell.Flush();
            }
        }
        catch (Exception ex) { Close(NetUtil.ErrorText(ex)); }
    }

    /// <summary>Terminalgröße ändern (Zeichen) – auch dem Server melden, damit vim/htop neu zeichnen.</summary>
    public void Resize(int cols, int rows)
    {
        if (cols == Terminal.Cols && rows == Terminal.Rows) return;
        Terminal.Resize(cols, rows);
        try { _shell?.ChangeWindowSize((uint)Terminal.Cols, (uint)Terminal.Rows, 0, 0); } catch { }
    }

    private int _closed;

    private void Close(string reason)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        try { _cts?.Cancel(); } catch { }
        Closed?.Invoke(reason ?? "");
    }

    public void Disconnect()
    {
        Close("");
        try { _shell?.Dispose(); } catch { }
        try { if (_client?.IsConnected == true) _client.Disconnect(); } catch { }
    }

    public void Dispose()
    {
        Disconnect();
        try { _client?.Dispose(); } catch { }
    }
}
