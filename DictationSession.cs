using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Whisper.net;

namespace Steve;

internal sealed class DictationSession : IDisposable
{
    private const string ModelResource = "Steve.SpeechModel";
    private readonly CancellationTokenSource stopping = new();
    private readonly MicrophoneInput mic;
    private readonly Channel<float[]> phrases = Channel.CreateUnbounded<float[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly object audioGate = new();
    private readonly SpeechChunks chunks = new(MicrophoneInput.SampleRate);
    private readonly DictationTarget target;
    private readonly string language;
    private bool recording = true;
    private int disposed;

    public static bool ModelAvailable => typeof(DictationSession).Assembly.GetManifestResourceInfo(ModelResource) is not null;
    public float Level => mic.Level;
    public string MicrophoneName => mic.Name;
    public bool IsTargetWindowActive => target.IsForeground;
    public event Action<string?>? Ended;

    public DictationSession(DictationTarget target, string language, string? device)
    {
        this.target = target;
        this.language = language is "en" or "es" ? language : "pt";
        mic = new MicrophoneInput(device);
        mic.Samples += OnAudio;
        mic.Ended += Report;
    }

    public void Start()
    {
        if (!ModelAvailable)
            throw new InvalidOperationException("Use o executável dos Releases para ter o modelo local de ditado.");
        mic.Start();
        _ = Task.Run(RecognizeAsync);
    }

    private async Task RecognizeAsync()
    {
        var cancellation = stopping.Token;
        try
        {
            using var factory = await LoadModelAsync(cancellation);
            using var processor = factory.CreateBuilder().WithLanguage(language).WithNoContext()
                .WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 1, 6)).Build();
            var words = new List<string>();
            await foreach (var samples in phrases.Reader.ReadAllAsync(cancellation))
            {
                await foreach (var result in processor.ProcessAsync(samples, cancellation))
                {
                    var fragment = Regex.Replace(result.Text, @"\s+", " ").Trim();
                    if (fragment.Length > 0 && fragment.Any(char.IsLetterOrDigit) &&
                        !(fragment.StartsWith('[') && fragment.EndsWith(']')) &&
                        !(fragment.StartsWith('(') && fragment.EndsWith(')')))
                        words.Add(fragment);
                }
            }
            if (words.Count > 0 && !target.TryWrite(string.Join(" ", words), cancellation))
                Report("Ditado encerrado · o campo de texto perdeu o foco.");
            else
                Report(null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report("O ditado local falhou. Confira o microfone e os requisitos do Windows.");
        }
    }

    internal static async Task<WhisperFactory> LoadModelAsync(CancellationToken cancellation)
    {
        await using var input = typeof(DictationSession).Assembly.GetManifestResourceStream(ModelResource)
            ?? throw new FileNotFoundException("Modelo de ditado ausente.");
        var model = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(model, cancellation);
        return WhisperFactory.FromBuffer(model);
    }

    private void OnAudio(float[] samples, float rms)
    {
        lock (audioGate)
        {
            if (recording && chunks.Push(samples, rms) is { } phrase)
                phrases.Writer.TryWrite(phrase);
        }
    }

    public void FinishRecording()
    {
        lock (audioGate)
        {
            recording = false;
            if (chunks.Flush() is { } tail)
                phrases.Writer.TryWrite(tail);
            phrases.Writer.TryComplete();
        }
        CloseMicrophone();
    }

    private void Report(string? message)
    {
        if (Volatile.Read(ref disposed) == 0)
            Ended?.Invoke(message);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        stopping.Cancel();
        lock (audioGate)
        {
            recording = false;
            phrases.Writer.TryComplete();
        }
        CloseMicrophone();
    }

    private void CloseMicrophone()
    {
        mic.Samples -= OnAudio;
        mic.Ended -= Report;
        mic.Dispose();
    }
}

internal sealed class SpeechChunks(int sampleRate)
{
    private readonly Queue<float[]> leadIn = new();
    private readonly List<float> speech = [];
    private int leadSamples;
    private int voiced;
    private int quiet;
    private float noiseFloor = .0015f;

    public float[]? Push(float[] samples, float rms)
    {
        var hasVoice = rms >= Math.Clamp(noiseFloor * 2.8f, .0035f, .018f);
        if (speech.Count == 0 && !hasVoice)
            noiseFloor += (rms - noiseFloor) * .06f;
        if (speech.Count == 0)
        {
            leadIn.Enqueue(samples);
            leadSamples += samples.Length;
            while (leadIn.Count > 1 && leadSamples > sampleRate * .30)
                leadSamples -= leadIn.Dequeue().Length;
            if (hasVoice)
            {
                foreach (var frame in leadIn)
                    speech.AddRange(frame);
                leadIn.Clear();
                leadSamples = 0;
                voiced = samples.Length;
                quiet = 0;
            }
            return null;
        }

        speech.AddRange(samples);
        if (hasVoice)
        {
            voiced += samples.Length;
            quiet = 0;
        }
        else
            quiet += samples.Length;
        if (quiet < sampleRate * .42 && speech.Count < sampleRate * 5)
            return null;

        return Flush();
    }

    public float[]? Flush()
    {
        var phrase = voiced >= sampleRate * .18 ? speech.ToArray() : null;
        speech.Clear();
        voiced = quiet = 0;
        return phrase;
    }
}
