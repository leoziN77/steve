using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Steve;

public partial class Island
{
    private const string VoiceInfo = "O áudio fica no PC. O microfone é usado durante o ditado ou o teste.";
    private readonly DispatcherTimer voiceMeter = new() { Interval = TimeSpan.FromMilliseconds(55) };
    private DictationShortcut? dictationShortcut;
    private DictationSession? speech;
    private bool voiceActive;
    private int voiceVersion;
    private int waveformFrame;
    private DateTimeOffset voiceNoticeUntil;
    private string voiceNotice = "";
    internal string DictationInfo { get; private set; } = VoiceInfo;

    private void InitializeDictation()
    {
        dictationShortcut = new DictationShortcut(Dispatcher, () => _ = ToggleDictationAsync(), () => StopDictation());
        voiceMeter.Tick += (_, _) => UpdateVoiceWave();
    }

    internal void ApplyDictationSettings()
    {
        if (voiceActive)
            StopDictation();
        try { dictationShortcut?.Set(Options.Dictation, Options.DictationShortcut); }
        catch (System.ComponentModel.Win32Exception) { ReportVoice("Não foi possível registrar o atalho de ditado no Windows.", "Atalho indisponível"); }
    }

    private async Task ToggleDictationAsync()
    {
        if (voiceActive)
        {
            StopDictation();
            return;
        }
        if (!Options.Dictation || dictationShortcut is null)
            return;
        if (!DictationSession.ModelAvailable)
        {
            ReportVoice("Use o executável dos Releases para ter o modelo local de ditado.", "Modelo ausente");
            return;
        }

        var version = ++voiceVersion;
        voiceActive = dictationShortcut.Active = true;
        try
        {
            var window = DictationTarget.ForegroundWindow;
            var target = await Task.Run(DictationTarget.Capture).WaitAsync(TimeSpan.FromSeconds(2));
            if (target is null && version == voiceVersion && window == DictationTarget.ForegroundWindow)
            {
                await Task.Delay(100);
                if (window == DictationTarget.ForegroundWindow)
                    target = await Task.Run(DictationTarget.Capture).WaitAsync(TimeSpan.FromSeconds(2));
            }
            if (version != voiceVersion)
                return;
            if (target is null || target.Window != window)
            {
                StopDictation();
                ReportVoice("Clique em um campo de texto editável e toque no atalho novamente.", "Selecione um campo");
                return;
            }

            if (!IsActive)
                SetPage(IslandPage.Compact);
            UpdateFullscreen();
            EyeVisual.Visibility = Visibility.Collapsed;
            VoiceWave.Visibility = Visibility.Visible;
            var session = new DictationSession(target, Options.DictationLanguage, Options.DictationMicrophone);
            speech = session;
            session.Ended += error => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(speech, session))
                    return;
                StopDictation();
                ReportVoice(error, "Ditado encerrado");
            });
            session.Start();
            voiceMeter.Start();
            DictationInfo = $"Ouvindo · {session.MicrophoneName}. Use Esc para parar.";
            portal?.RefreshDictation();
            RefreshLabels();
            ResizeIsland(animate: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version != voiceVersion)
                return;
            StopDictation();
            ReportVoice(ex is InvalidOperationException ? ex.Message : "Confira o microfone selecionado e o acesso ao microfone no Windows.", "Ditado indisponível");
        }
    }

    private void StopDictation()
    {
        voiceVersion++;
        voiceActive = false;
        if (dictationShortcut is not null)
            dictationShortcut.Active = false;
        var session = speech;
        speech = null;
        voiceMeter.Stop();
        session?.Dispose();
        EyeVisual.Visibility = Visibility.Visible;
        VoiceWave.Visibility = Visibility.Collapsed;
        DictationInfo = VoiceInfo;
        portal?.RefreshDictation();
        RefreshLabels();
        ResizeIsland(animate: true);
    }

    private void ReportVoice(string status, string notice)
    {
        DictationInfo = status;
        voiceNotice = notice;
        voiceNoticeUntil = DateTimeOffset.Now.AddSeconds(4);
        portal?.RefreshDictation();
        RefreshLabels();
        ResizeIsland(animate: true);
    }

    private void UpdateVoiceWave()
    {
        if (speech is not { } session)
            return;
        if (!session.IsTargetWindowActive)
        {
            StopDictation();
            ReportVoice("Ditado encerrado · você trocou de janela.", "Ditado encerrado");
            return;
        }
        var level = session.Level;
        waveformFrame++;
        for (var index = 0; index < VoiceWave.Children.Count; index++)
        {
            var bar = (Border)VoiceWave.Children[index];
            var wave = .65 + Math.Sin(waveformFrame * .55 + index * 1.1) * .32;
            var target = 4 + (16 - Math.Abs(index - 2) * 3) * level * wave;
            bar.Height += (target - bar.Height) * .65;
        }
    }

    private void ShutdownDictation()
    {
        voiceVersion++;
        voiceMeter.Stop();
        dictationShortcut?.Dispose();
        var session = speech;
        speech = null;
        session?.Dispose();
    }
}
