using System.Buffers.Binary;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Steve;

internal sealed record MicrophoneChoice(string? Id, string Label)
{
    public override string ToString() => Label;
}

internal sealed class MicrophoneInput : IDisposable
{
    public const int SampleRate = 16000;
    private readonly MMDevice device;
    private readonly WasapiCapture capture;
    private int disposed;
    private float level;

    public string Name { get; }
    public float Level => Volatile.Read(ref level);
    public event Action<float[], float>? Samples;
    public event Action<string>? Ended;

    public MicrophoneInput(string? id)
    {
        using var enumerator = new MMDeviceEnumerator();
        if (string.IsNullOrEmpty(id))
            device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        else
        {
            // Never fall back to another microphone when an explicitly chosen one is unavailable.
            var selected = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            MMDevice? found = null;
            foreach (var candidate in selected)
            {
                if (found is null && string.Equals(candidate.ID, id, StringComparison.OrdinalIgnoreCase))
                    found = candidate;
                else
                    candidate.Dispose();
            }
            device = found ?? throw new InvalidOperationException("O microfone selecionado está desconectado. Escolha uma entrada em Configurações → Ditado.");
        }

        try
        {
            Name = device.FriendlyName;
            capture = new WasapiCapture(device, false, 70) { WaveFormat = new WaveFormat(SampleRate, 16, 1) };
            capture.DataAvailable += OnAudio;
            capture.RecordingStopped += OnStopped;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public static MicrophoneChoice[] List()
    {
        using var enumerator = new MMDeviceEnumerator();
        var options = new List<MicrophoneChoice> { new(null, "Padrão do Windows") };
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            using (device)
                options.Add(new(device.ID, device.FriendlyName));
        }
        return options.ToArray();
    }

    public void Start() => capture.StartRecording();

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
        Volatile.Write(ref level, Math.Clamp(rms * 14, 0, 1));
        Samples?.Invoke(samples, rms);
    }

    private void OnStopped(object? sender, StoppedEventArgs args)
    {
        if (Volatile.Read(ref disposed) == 0)
            Ended?.Invoke(args.Exception is null ? "O microfone parou de responder." : "O Windows interrompeu o acesso ao microfone.");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        capture.DataAvailable -= OnAudio;
        capture.RecordingStopped -= OnStopped;
        try { capture.Dispose(); }
        finally { device.Dispose(); }
    }
}
