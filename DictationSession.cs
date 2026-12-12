using System.Buffers.Binary;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using NAudio.Wave;
using Whisper.net;

namespace Steve;

internal sealed class DictationSession : IDisposable
{
    private const int SampleRate = 16000;
    private const string ModelResource = "Steve.SpeechModel";
    private readonly CancellationTokenSource stopping = new();
    private readonly WaveInEvent mic = new() { DeviceNumber = -1, WaveFormat = new WaveFormat(SampleRate, 16, 1), BufferMilliseconds = 60 };
    private readonly Channel<float[]> phrases = Channel.CreateBounded<float[]>(new BoundedChannelOptions(12)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly SpeechChunks chunks = new(SampleRate);
    private readonly DictationTarget target;
    private readonly string language;
    private int disposed;
    private float level;

    public static bool ModelAvailable => typeof(DictationSession).Assembly.GetManifestResourceInfo(ModelResource) is not null;
    public float Level => Volatile.Read(ref level);
    public bool IsTargetWindowActive => target.IsForeground;
    public event Action<string>? Ended;

    public DictationSession(DictationTarget target, string language)
    {
        this.target = target;
        this.language = language is "en" or "es" ? language : "pt";
        mic.DataAvailable += OnAudio;
        mic.RecordingStopped += OnRecordingStopped;
    }

    public void Start()
    {
        if (!ModelAvailable)
            throw new InvalidOperationException("Use o executável dos Releases para ter o modelo local de ditado.");
        mic.StartRecording();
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
            var wroteText = false;
            await foreach (var samples in phrases.Reader.ReadAllAsync(cancellation))
            {
                var words = new List<string>();
                await foreach (var result in processor.ProcessAsync(samples, cancellation))
                {
                    var fragment = Regex.Replace(result.Text, @"\s+", " ").Trim();
                    if (fragment.Length > 0 && fragment.Any(char.IsLetterOrDigit) &&
                        !(fragment.StartsWith('[') && fragment.EndsWith(']')) &&
                        !(fragment.StartsWith('(') && fragment.EndsWith(')')))
                        words.Add(fragment);
                }
                if (words.Count == 0)
                    continue;
                var text = string.Join(" ", words);
                if (!target.TryWrite(wroteText ? $" {text}" : text, cancellation))
                {
                    Report("Ditado encerrado · o campo de texto perdeu o foco.");
                    return;
                }
                wroteText = true;
            }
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

    private void OnAudio(object? sender, WaveInEventArgs args)
    {
        if (Volatile.Read(ref disposed) != 0 || args.BytesRecorded < 2)
            return;
        var samples = new float[args.BytesRecorded / 2];
        double power = 0;
        for (var index = 0; index < samples.Length; index++)
        {
            var sample = BinaryPrimitives.ReadInt16LittleEndian(args.Buffer.AsSpan(index * 2, 2)) / 32768f;
            samples[index] = sample;
            power += sample * sample;
        }
        var rms = (float)Math.Sqrt(power / samples.Length);
        Volatile.Write(ref level, Math.Clamp(rms * 9, 0, 1));
        if (chunks.Push(samples, rms) is { } phrase)
            phrases.Writer.TryWrite(phrase);
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs args) =>
        Report(args.Exception is null ? "O microfone foi desconectado." : "O Windows interrompeu o acesso ao microfone.");

    private void Report(string message)
    {
        if (Volatile.Read(ref disposed) == 0)
            Ended?.Invoke(message);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        stopping.Cancel();
        mic.DataAvailable -= OnAudio;
        mic.RecordingStopped -= OnRecordingStopped;
        mic.Dispose();
        phrases.Writer.TryComplete();
    }
}

internal sealed class SpeechChunks(int sampleRate)
{
    private readonly Queue<float[]> leadIn = new();
    private readonly List<float> speech = [];
    private int leadSamples;
    private int voiced;
    private int quiet;

    public float[]? Push(float[] samples, float rms)
    {
        var hasVoice = rms >= .011f;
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
        if (quiet < sampleRate * .56 && speech.Count < sampleRate * 8)
            return null;

        var phrase = voiced >= sampleRate * .24 ? speech.ToArray() : null;
        speech.Clear();
        voiced = quiet = 0;
        return phrase;
    }
}
