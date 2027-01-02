using System.IO;
using System.Runtime.InteropServices;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Recognition.SrgsGrammar;
using NetStuff.Infrastructure;
using NetStuff.Services;

namespace NetStuff.Platforms.Windows;

/// <summary>
/// Sprachsteuerung über die in Windows eingebaute Desktop-Spracherkennung (SAPI). Arbeitet vollständig auf dem Gerät, ohne Cloud
/// und ohne Einwilligung in die Online-Spracherkennung.
/// Erster Durchgang: feste Befehlsgrammatik. Nur wenn sie nichts versteht, wertet ein zweiter dieselbe Aufnahme als „Werkzeug + beliebige Domain“ aus.
/// </summary>
public sealed class WindowsSpeechRecognizer : ISpeechRecognizer
{
    /// <summary>Test: WAV-Datei statt Mikrofon (--wav datei.wav).</summary>
    public static string TestWav { get; set; }
    /// <summary>Test: die WAV-Datei (16 kHz, 16 Bit, mono) in Echtzeit wie ein gewähltes Mikrofon einspielen (--wav datei.wav --live).</summary>
    public static bool TestLive { get; set; }

    public Task<string> ListenAsync(SpeechVocabulary vocabulary, Action<string> partial, CancellationToken ct) =>
        Task.Run(() => ListenCoreAsync(vocabulary, partial, ct), ct);

    private static async Task<string> ListenCoreAsync(SpeechVocabulary vocabulary, Action<string> partial, CancellationToken ct)
    {
        using var engine = Create(vocabulary, false);
        var settings = AppSettings.Current;
        // Gewähltes Mikrofon: selbst aufnehmen und übergeben – die Erkennung selbst kennt nur das Standardmikrofon.
        // Wird vor der Erkennung freigegeben (using in umgekehrter Reihenfolge), damit sie nicht auf Ton wartet.
        using var mic = TestWav == null && !string.IsNullOrEmpty(settings.SpeechMicrophone) ? new WindowsMicrophone(settings.SpeechMicrophone, settings.SpeechMicrophoneName) : null;
        using var live = mic?.Stream ?? (TestWav != null && TestLive ? PlayLive(TestWav) : null);
        try
        {
            if (live != null) engine.SetInputToAudioStream(live, new SpeechAudioFormatInfo(LiveAudioStream.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            else if (TestWav != null) engine.SetInputToWaveFile(TestWav);
            else engine.SetInputToDefaultAudioDevice();
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or UnauthorizedAccessException)
        {
            throw new SpeechException("Kein Mikrofon gefunden. Bitte ein Mikrofon anschließen und in den Windows-Einstellungen unter Datenschutz und Sicherheit → Mikrofon den Zugriff für Desktop-Apps erlauben.", ex);
        }
        engine.InitialSilenceTimeout = TimeSpan.FromSeconds(7);
        engine.BabbleTimeout = TimeSpan.FromSeconds(12);
        // etwas großzügiger als der Standard, damit eine Denkpause zwischen Werkzeug und Ziel nicht abschneidet
        engine.EndSilenceTimeout = TimeSpan.FromMilliseconds(600);
        engine.EndSilenceTimeoutAmbiguous = TimeSpan.FromMilliseconds(1100);

        bool signal = false;
        engine.AudioLevelUpdated += (_, e) => signal |= e.AudioLevel > 0;
        engine.SpeechHypothesized += (_, e) => partial?.Invoke(e.Result.Text);
        RecognitionResult rejected = null;
        engine.SpeechRecognitionRejected += (_, e) => rejected = e.Result;

        var done = new TaskCompletionSource<RecognizeCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.RecognizeCompleted += (_, e) => done.TrySetResult(e);
        engine.RecognizeAsync(RecognizeMode.Single);
        RecognizeCompletedEventArgs end;
        using (ct.Register(engine.RecognizeAsyncCancel)) end = await done.Task;
        ct.ThrowIfCancellationRequested();
        if (end.Error != null)
            throw new SpeechException("Die Spracherkennung wurde unterbrochen. Bitte prüfen, ob das Mikrofon angeschlossen und der Zugriff erlaubt ist.", end.Error);

        if (end.Result != null) return end.Result.Text;
        if (IsUsable(rejected, vocabulary)) return rejected.Text;
        if (rejected?.Audio is { } audio) return SecondPass(vocabulary, audio, ct);
        if (mic != null)
        {
            if (!mic.Stream.HasSignal)
                throw new SpeechException(L.F("Vom Mikrofon „{0}“ kommt kein Ton. Bitte prüfen, ob es stumm geschaltet ist, oder unter Einstellungen → Sprachsteuerung ein anderes wählen.", settings.SpeechMicrophoneName));
            return "";
        }
        if (!signal && TestWav == null)
            throw new SpeechException("Vom Windows-Standardmikrofon kommt kein Ton. Bitte prüfen, ob es stumm geschaltet ist, oder unter Einstellungen → Sprachsteuerung ein anderes Mikrofon wählen.");
        return "";
    }

    private static LiveAudioStream PlayLive(string wav)
    {
        var stream = new LiveAudioStream();
        var pcm = File.ReadAllBytes(wav).AsSpan(44).ToArray();
        _ = Task.Run(async () =>
        {
            const int block = LiveAudioStream.SampleRate * 2 / 20;
            for (int i = 0; i < 400; i++)   // danach Stille, wie ein echtes Mikrofon
            {
                var b = new byte[block];
                if (i * block < pcm.Length) pcm.AsSpan(i * block, Math.Min(block, pcm.Length - i * block)).CopyTo(b);
                stream.Feed(b);
                await Task.Delay(50);
            }
            stream.End();
        });
        return stream;
    }

    private static string SecondPass(SpeechVocabulary vocabulary, RecognizedAudio audio, CancellationToken ct)
    {
        using var wav = new MemoryStream();
        audio.WriteToWaveStream(wav);
        wav.Position = 0;
        using var engine = Create(vocabulary, true);
        engine.SetInputToWaveStream(wav);
        RecognitionResult rejected = null;
        engine.SpeechRecognitionRejected += (_, e) => rejected = e.Result;
        var result = engine.Recognize();
        ct.ThrowIfCancellationRequested();
        return result?.Text ?? (IsUsable(rejected, vocabulary) ? rejected.Text : "");
    }

    /// <summary>
    /// Knapp verworfene Ergebnisse trotzdem anzeigen: ausgeführt wird erst nach Enter. Grenzen gemessen – Alltagssätze lagen
    /// bei höchstens 0,18 (deutsch) bzw. 0,49 (englisch).
    /// </summary>
    private static bool IsUsable(RecognitionResult r, SpeechVocabulary v) => r != null && r.Text != "" && r.Confidence >= (v.German ? 0.25f : 0.5f);

    private static SpeechRecognitionEngine Create(SpeechVocabulary vocabulary, bool freeDomains)
    {
        SpeechRecognitionEngine engine = null;
        try
        {
            var language = vocabulary.Culture[..2];
            var installed = SpeechRecognitionEngine.InstalledRecognizers().Where(r => r.Culture.TwoLetterISOLanguageName == language).ToList();
            var info = installed.FirstOrDefault(r => r.Culture.Name == vocabulary.Culture) ?? installed.FirstOrDefault();
            if (info == null)
                throw new SpeechException(vocabulary.German
                    ? "Die deutsche Spracherkennung ist in Windows nicht installiert. Einstellungen → Zeit und Sprache → Sprache und Region → Deutsch → Sprachoptionen → Spracherkennung herunterladen."
                    : "Die englische Spracherkennung ist in Windows nicht installiert. Einstellungen → Zeit und Sprache → Sprache und Region → Englisch → Sprachoptionen → Spracherkennung herunterladen.");
            engine = new SpeechRecognitionEngine(info);
            // Grammatik muss die Kultur des Erkenners tragen (z. B. de-AT, en-GB)
            var srgs = vocabulary.ToSrgs(freeDomains).Replace($"xml:lang=\"{vocabulary.Culture}\"", $"xml:lang=\"{info.Culture.Name}\"");
            using var xml = System.Xml.XmlReader.Create(new StringReader(srgs));
            engine.LoadGrammar(new Grammar(new SrgsDocument(xml)));
            return engine;
        }
        catch (Exception ex) when (ex is not SpeechException)
        {
            engine?.Dispose();
            throw new SpeechException("Die Windows-Spracherkennung lässt sich nicht starten.", ex);
        }
    }
}
