using AVFoundation;
using Foundation;
using NetStuff.Services;
using Speech;

namespace NetStuff.iOS;

/// <summary>
/// Sprachsteuerung über Apples Spracherkennung – ausschließlich auf dem Gerät (<c>RequiresOnDeviceRecognition</c>), Aufnahmen gehen nie an Apple.
/// Apple nimmt keine Grammatik an, nur Hinweiswörter; Adressen und Namen bringt <see cref="SpeechVocabulary.ToCommand"/> in Form.
/// </summary>
internal sealed class IosSpeechRecognizer : ISpeechRecognizer
{
    private static readonly TimeSpan FirstWord = TimeSpan.FromSeconds(7), Pause = TimeSpan.FromSeconds(1.3), Longest = TimeSpan.FromSeconds(15);

    public async Task<string> ListenAsync(SpeechVocabulary vocabulary, Action<string> partial, CancellationToken ct)
    {
        await RequestAccessAsync();
        ct.ThrowIfCancellationRequested();

        using var recognizer = new SFSpeechRecognizer(new NSLocale(vocabulary.Culture));
        if (!recognizer.Available || !recognizer.SupportsOnDeviceRecognition)
            throw new SpeechException("Die Spracherkennung auf dem Gerät ist für diese Sprache nicht verfügbar. Bitte unter Einstellungen → Allgemein → Tastatur die Diktierfunktion einschalten und die Sprache laden.");

        using var request = new SFSpeechAudioBufferRecognitionRequest
        {
            ShouldReportPartialResults = true,
            RequiresOnDeviceRecognition = true,
            TaskHint = SFSpeechRecognitionTaskHint.Search,
            ContextualStrings = vocabulary.Hints.ToArray(),
        };
        using var engine = new AVAudioEngine();
        var session = AVAudioSession.SharedInstance();
        SFSpeechRecognitionTask task = null;
        bool tapped = false;
        try
        {
            session.SetCategory(AVAudioSessionCategory.Record, AVAudioSessionCategoryOptions.DuckOthers, out var error);
            if (error == null) session.SetActive(true, out error);
            var input = error == null ? engine.InputNode : null;
            var format = input?.GetBusOutputFormat(0);
            if (format == null || format.SampleRate <= 0 || format.ChannelCount == 0)
                throw new SpeechException("Das Mikrofon ist gerade nicht verfügbar, zum Beispiel wegen eines Anrufs.");

            var gate = new object();
            var text = "";
            var changed = DateTime.UtcNow;
            var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            task = recognizer.GetRecognitionTask(request, (result, err) =>
            {
                if (result != null)
                {
                    var heard = result.BestTranscription.FormattedString;
                    lock (gate) { if (heard != text) { text = heard; changed = DateTime.UtcNow; } }
                    if (result.Final) { done.TrySetResult(heard); return; }
                    partial?.Invoke(heard);
                }
                // „nichts gehört“ kommt ebenfalls als Fehler – dann gilt, was bis dahin verstanden wurde
                if (err != null) lock (gate) done.TrySetResult(text);
            });
            input.InstallTapOnBus(0, 1024, format, (buffer, _) => request.Append(buffer));
            tapped = true;
            engine.Prepare();
            if (!engine.StartAndReturnError(out _)) throw new SpeechException("Das Mikrofon ist gerade nicht verfügbar, zum Beispiel wegen eines Anrufs.");

            // Apple beendet die Aufnahme nicht von selbst: nach einer Sprechpause abschließen
            var started = DateTime.UtcNow;
            changed = started;
            while (!done.Task.IsCompleted)
            {
                await Task.WhenAny(done.Task, Task.Delay(100, ct));
                ct.ThrowIfCancellationRequested();
                bool finished;
                lock (gate) finished = DateTime.UtcNow - changed > (text == "" ? FirstWord : Pause);
                if (finished || DateTime.UtcNow - started > Longest) break;
            }
            request.EndAudio();
            await Task.WhenAny(done.Task, Task.Delay(1500, ct));
            ct.ThrowIfCancellationRequested();
            lock (gate) return done.Task.IsCompleted ? done.Task.Result : text;
        }
        finally
        {
            if (tapped) engine.InputNode.RemoveTapOnBus(0);
            engine.Stop();
            task?.Cancel();
            task?.Dispose();
            session.SetActive(false, AVAudioSessionSetActiveOptions.NotifyOthersOnDeactivation, out _);
        }
    }

    private static async Task RequestAccessAsync()
    {
        var speech = new TaskCompletionSource<SFSpeechRecognizerAuthorizationStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        SFSpeechRecognizer.RequestAuthorization(s => speech.TrySetResult(s));
        if (await speech.Task != SFSpeechRecognizerAuthorizationStatus.Authorized)
            throw new SpeechException("Net-Stuff darf die Spracherkennung nicht verwenden. Bitte in den iOS-Einstellungen unter Net-Stuff erlauben.");

        var microphone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (OperatingSystem.IsIOSVersionAtLeast(17)) AVAudioApplication.RequestRecordPermission(ok => microphone.TrySetResult(ok));
        else AVAudioSession.SharedInstance().RequestRecordPermission(ok => microphone.TrySetResult(ok));
        if (!await microphone.Task)
            throw new SpeechException("Net-Stuff darf das Mikrofon nicht verwenden. Bitte in den iOS-Einstellungen unter Net-Stuff erlauben.");
    }
}
