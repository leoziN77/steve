using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Steve;

public partial class Island : Window
{
    private const double ExpandedFrameWidth = 552;
    private const double ReservedFrameHeight = 400;
    private static readonly DependencyProperty AnimatedIslandSizeProperty = DependencyProperty.Register(
        "AnimatedIslandSize", typeof(Size), typeof(Island), new PropertyMetadata(new Size(146, 42), OnAnimatedIslandSizeChanged));
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private readonly SpotifyService spotify = new();
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTimeOffset nextBlink = DateTimeOffset.Now.AddSeconds(4);
    private DateTimeOffset nextWeather;
    private CancellationTokenSource weatherCancellation = new();
    private Portal? portal;
    private Track? track;
    private CityWeather? forecast;
    private City? weatherCity;
    private enum IslandPage { Compact, Overview, Music, Codex, Week, System }
    private enum EyeMode { Idle, MusicStill, MusicMotion }
    private IslandPage page;
    private EyeMode eyeMode;
    private bool ExpandedView => page != IslandPage.Compact;
    private bool HasSpotifyTrack => Options.Spotify && track is not null;
    private bool MusicPlaying => Options.Spotify && track?.Playing == true;
    private bool stayOnDashboard;
    private bool pollingSpotify;
    private bool controllingSpotify;
    private bool codexPending;
    private bool hiddenForFullscreen;
    private int fullscreenTicks;
    private bool converting;
    private bool draggingImage;
    private bool loaded;
    private DateTimeOffset conversionNoticeUntil;
    private string? conversionNotice;
    private Size targetSize;
    private bool resizing;
    private int resizeVersion;

    internal Preferences Options { get; } = Preferences.Load();
    internal string SpotifyInfo { get; private set; } = "Aguardando o Spotify.";
    internal string WeatherInfo { get; private set; } = "";

    public Island()
    {
        InitializeComponent();
        ApplyAccent();
        collapseTimer.Tick += (_, _) => CheckOutsideClick();
        EnsureFrame(Monitors.WorkAreaInDips(Monitors.Selected(Options.Monitor)), 42);
        FloatingWindow.Configure(this, passive: true);
        InitializeDashboard();
        InitializeDictation();
        var menu = new System.Windows.Controls.ContextMenu();
        var quit = new System.Windows.Controls.MenuItem { Header = "Sair da Steve" };
        quit.Click += (_, _) => Close();
        menu.Items.Add(quit);
        Shell.ContextMenu = menu;
        tick.Tick += (_, _) =>
        {
            UpdateFullscreen();
            if (IsVisible)
                FloatingWindow.KeepAbove(this);
            Refresh();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Place();
            ResizeIsland(animate: false);
        });
        IsVisibleChanged += (_, _) => UpdateDashboard();
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (loaded)
            return;
        loaded = true;
        Place();
        ApplyDictationSettings();
        Refresh();
        ResizeIsland(animate: false);
        tick.Start();
        if (Environment.GetCommandLineArgs().Contains("--settings", StringComparer.OrdinalIgnoreCase))
            Dispatcher.BeginInvoke(ShowPortal);
    }

    private void OnDisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        Place();
        ResizeIsland(animate: false);
        portal?.RefreshDisplays();
    });

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var size = e.NewSize;
        RoundClip.Rect = new Rect(0, 0, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2));
        var radius = 21 + Math.Clamp((size.Height - 42) / 15, 0, 10);
        RoundClip.RadiusX = RoundClip.RadiusY = radius - 1;
        Shell.CornerRadius = new CornerRadius(radius);
    }

    private void Place() => Monitors.Place(this, Monitors.Selected(Options.Monitor), Math.Clamp(Options.Offset, 0, 72), center: false);

    internal void ApplyOptions()
    {
        ApplyAccent();
        UpdateCollapseTimer();
        Place();
        UpdateFullscreen();
        if (weatherCity != Options.City || !Options.Weather)
        {
            weatherCancellation.Cancel();
            weatherCancellation.Dispose();
            weatherCancellation = new();
            weatherCity = Options.City;
            forecast = null;
            nextWeather = default;
        }
        Refresh();
        UpdateEyes();
        ResizeIsland(animate: false);
    }

    private void Refresh()
    {
        RefreshLabels();
        if (Options.Motion && track?.Playing != true && DateTimeOffset.Now >= nextBlink)
            Blink();

        _ = RefreshSpotifyAsync();
        if (Options.Weather && Options.City is { } city && DateTimeOffset.UtcNow >= nextWeather)
            _ = RefreshWeatherAsync(city, weatherCancellation.Token);
    }

    private void RefreshLabels()
    {
        var now = WeatherService.LocalTime(Options.City);
        var parts = new List<string>();
        if (Options.Clock)
            parts.Add(now.ToString("HH:mm", Portuguese));
        if (Options.Date)
            parts.Add(now.ToString("dd MMM", Portuguese).TrimEnd('.'));
        if (Options.Weather)
            parts.Add(forecast is { } weather ? $"{weather.Temperature:0}°" : "—°");
        var info = string.Join("  ·  ", parts);
        Summary.Text = speech is not null ? "Ouvindo…" : DateTimeOffset.Now < voiceNoticeUntil ? voiceNotice
            : draggingImage ? "Solte para converter" : DateTimeOffset.Now < conversionNoticeUntil ? conversionNotice
            : codexPending && page != IslandPage.Codex ? $"{AgentName} aguardando" : ExpandedView
                ? parts.Count > 0 ? $"Steve  ·  {info}" : "Steve"
                : parts.Count > 0 ? info : track?.Playing == true ? track.Title : "";
        Summary.Visibility = string.IsNullOrWhiteSpace(Summary.Text) ? Visibility.Collapsed : Visibility.Visible;
        var limits = forecast is { Low: double low, High: double high } ? $" · mín. {low:0}° · máx. {high:0}°" : "";
        WeatherInfo = forecast is { } current ? $"{current.Temperature:0} °C · {current.Condition}{limits}" : "";
        Summary.ToolTip = Options.City is { } city && WeatherInfo.Length > 0 ? $"{city.Name} · {WeatherInfo}" : null;
        portal?.RefreshWeather();
    }

    private async Task RefreshWeatherAsync(City city, CancellationToken cancellation)
    {
        nextWeather = DateTimeOffset.UtcNow.AddMinutes(15);
        try
        {
            var value = await WeatherService.ForecastAsync(city, cancellation);
            if (!cancellation.IsCancellationRequested && Options.City == city && Options.Weather)
            {
                weatherCity = city;
                forecast = value;
                RefreshLabels();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (!cancellation.IsCancellationRequested)
                nextWeather = DateTimeOffset.UtcNow.AddMinutes(2);
        }
    }

    private async Task RefreshSpotifyAsync()
    {
        if (!Options.Spotify)
        {
            SpotifyInfo = "Integração desativada.";
            RenderTrack(null);
            return;
        }
        if (pollingSpotify)
            return;

        pollingSpotify = true;
        try
        {
            var current = await spotify.ReadAsync();
            if (!Options.Spotify)
                return;
            SpotifyInfo = current is null ? "Dê play no Spotify para Windows para conectar." : $"Conectado · {current.Title}";
            RenderTrack(current);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!Options.Spotify)
                return;
            SpotifyInfo = "O Windows não disponibilizou a sessão do Spotify.";
            RenderTrack(null);
        }
        finally { pollingSpotify = false; }
    }

    private void RenderTrack(Track? current)
    {
        var wasPlaying = track?.Playing == true;
        if (!ReferenceEquals(track?.Cover, current?.Cover))
        {
            Backdrop.Source = current?.Cover;
            AlbumTile.Background = current?.Cover is { } cover ? new ImageBrush(cover) { Stretch = Stretch.UniformToFill } : null;
        }
        track = current;
        var playing = current?.Playing == true;
        Backdrop.Visibility = BackdropShade.Visibility = playing && current?.Cover is not null && Options.AlbumColors
            ? Visibility.Visible : Visibility.Collapsed;
        ThemeBackdrop.Visibility = Backdrop.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateEyes();
        TrackTitle.Text = current?.Title ?? "Spotify";
        TrackArtist.Text = current?.Artist ?? "Dê play no Spotify para Windows.";
        PlayIcon.Text = playing ? "\uE769" : "\uE768";
        Play.ToolTip = playing ? "Pausar" : "Reproduzir";
        System.Windows.Automation.AutomationProperties.SetName(Play, (string)Play.ToolTip);
        Previous.IsEnabled = current?.Previous == true && !controllingSpotify;
        Play.IsEnabled = current?.Toggle == true && !controllingSpotify;
        Next.IsEnabled = current?.Next == true && !controllingSpotify;
        Transport.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        RefreshLabels();
        portal?.RefreshSpotify();
        if (page == IslandPage.Music && (!HasSpotifyTrack || (wasPlaying && !MusicPlaying)))
        {
            stayOnDashboard = false;
            SetPage(IslandPage.Overview);
        }
        else if (page == IslandPage.Overview && MusicPlaying && !wasPlaying && !stayOnDashboard)
            SetPage(IslandPage.Music);
        else if (page is IslandPage.Overview or IslandPage.Compact)
        {
            UpdateHeaderActions();
            ResizeIsland(animate: true);
        }
    }

    private async void ControlMusic(object sender, RoutedEventArgs e)
    {
        if (controllingSpotify || !Options.Spotify)
            return;
        controllingSpotify = true;
        RenderTrack(track);
        try
        {
            if (!await spotify.ControlAsync((string)((Button)sender).Tag))
                TrackArtist.Text = "O Spotify recusou o controle.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { TrackArtist.Text = "Controle indisponível no Spotify."; }
        finally
        {
            controllingSpotify = false;
            await RefreshSpotifyAsync();
            if (pollingSpotify)
                RenderTrack(track);
        }
    }

    private double DesiredHeight => page switch
    {
        IslandPage.Overview => 182,
        IslandPage.Music => 172,
        IslandPage.Codex => 312,
        IslandPage.System => 242,
        _ => 42
    };

    private void Toggle(object sender, RoutedEventArgs e)
    {
        stayOnDashboard = false;
        SetPage(ExpandedView ? IslandPage.Compact : codexPending ? IslandPage.Codex : MusicPlaying ? IslandPage.Music : IslandPage.Overview);
        if (Options.Motion && !ExpandedView && track?.Playing != true)
            Blink();
    }

    private void SetPage(IslandPage next)
    {
        if (page == next)
            return;

        page = next;
        UpdateCollapseTimer();
        FloatingWindow.SetPassive(this, !ExpandedView);
        UpdateHeaderActions();
        EyeButton.HorizontalAlignment = ExpandedView ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Stretch;
        if (ExpandedView)
        {
            OverviewPage.Visibility = page == IslandPage.Overview ? Visibility.Visible : Visibility.Collapsed;
            MusicPage.Visibility = page == IslandPage.Music ? Visibility.Visible : Visibility.Collapsed;
            CodexPage.Visibility = page == IslandPage.Codex ? Visibility.Visible : Visibility.Collapsed;
            WeekPage.Visibility = page == IslandPage.Week ? Visibility.Visible : Visibility.Collapsed;
            SystemPage.Visibility = page == IslandPage.System ? Visibility.Visible : Visibility.Collapsed;
            Expanded.Visibility = Visibility.Visible;
            if (Options.Motion)
                Expanded.Opacity = .25;
            PageOffset.Y = Options.Motion ? 8 : 0;
            Animate(PageOffset, TranslateTransform.YProperty, 0, Options.Motion ? 280 : 0);
        }
        RefreshLabels();
        ResizeIsland(animate: true);
        Animate(Expanded, OpacityProperty, ExpandedView ? 1 : 0, Options.Motion ? ExpandedView ? 240 : 125 : 0, () =>
        {
            if (!ExpandedView)
                Expanded.Visibility = Visibility.Collapsed;
        });
        UpdateDashboard();
        if (page is IslandPage.Week or IslandPage.Overview)
            _ = LoadWeekAsync();
        if (page == IslandPage.Codex)
        {
            Activate();
            Dispatcher.BeginInvoke(() =>
            {
                if (page == IslandPage.Codex && CodexReviewHost.Visibility != Visibility.Visible)
                    CodexPrompt.Focus();
            }, DispatcherPriority.Input);
        }
    }

    private void UpdateHeaderActions()
    {
        SettingsButton.Visibility = ExpandedView ? Visibility.Visible : Visibility.Collapsed;
        ShowDashboardButton.Visibility = page == IslandPage.Music ? Visibility.Visible : Visibility.Collapsed;
        ShowSpotifyButton.Visibility = page == IslandPage.Overview && HasSpotifyTrack && !MusicPlaying ? Visibility.Visible : Visibility.Collapsed;
        BackToOverview.Visibility = (page == IslandPage.Overview && MusicPlaying) || page is IslandPage.Codex or IslandPage.Week or IslandPage.System
            ? Visibility.Visible : Visibility.Collapsed;
        var label = page == IslandPage.Overview ? "Voltar ao Spotify" : "Voltar aos cartões";
        BackToOverview.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(BackToOverview, label);
    }

    private void ResizeIsland(bool animate)
    {
        var desiredWidth = page switch
        {
            IslandPage.Codex => 552,
            IslandPage.Overview => 548,
            IslandPage.Music => 332,
            IslandPage.Week => 364,
            IslandPage.System => 508,
            _ => Math.Clamp(74 + Summary.Text.Length * 6.7, 82, 235)
        };
        var area = Monitors.WorkAreaInDips(Monitors.Selected(Options.Monitor));
        var width = Math.Min(desiredWidth, Math.Max(82, area.Width - 16));
        var requestedHeight = page == IslandPage.Week ? MeasureWeekHeight(width) : DesiredHeight;
        var height = Math.Min(requestedHeight, Math.Max(42, area.Height - Math.Clamp(Options.Offset, 0, 72) - 8));
        EnsureFrame(area, height);
        var size = new Size(width, height);
        var motion = animate && Options.Motion;
        if (targetSize == size && (motion || !resizing))
            return;
        targetSize = size;
        TransitionSize(size, motion);
    }

    private void EnsureFrame(Size area, double contentHeight)
    {
        // A fixed layered-window surface prevents the compositor from presenting an old
        // bitmap at a second position while the island is changing size.
        var width = Math.Min(ExpandedFrameWidth, Math.Max(82, area.Width - 16));
        var maximumHeight = Math.Max(42, area.Height - Math.Clamp(Options.Offset, 0, 72) - 8);
        var height = Math.Min(maximumHeight, Math.Max(ReservedFrameHeight, Math.Max(IslandFrame.Height, contentHeight)));
        if (IslandFrame.Width != width)
            IslandFrame.Width = width;
        if (IslandFrame.Height != height)
            IslandFrame.Height = height;
    }

    private void TransitionSize(Size destination, bool animate)
    {
        var current = new Size(Shell.Width, Shell.Height);
        var version = ++resizeVersion;
        if (!animate || current == destination)
        {
            FinishResize(destination);
            return;
        }

        resizing = true;
        var animation = new SizeAnimationUsingKeyFrames();
        animation.KeyFrames.Add(new LinearSizeKeyFrame(current, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new SplineSizeKeyFrame(destination, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(340)),
            new KeySpline(.30, .65, .28, 1)));
        animation.Completed += (_, _) =>
        {
            if (resizeVersion == version)
                FinishResize(destination);
        };
        BeginAnimation(AnimatedIslandSizeProperty, animation);
    }

    private void FinishResize(Size size)
    {
        SetValue(AnimatedIslandSizeProperty, size);
        BeginAnimation(AnimatedIslandSizeProperty, null);
        resizing = false;
    }

    private static void OnAnimatedIslandSizeChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var island = (Island)sender;
        var size = (Size)e.NewValue;
        island.Shell.Width = size.Width;
        island.Shell.Height = size.Height;
    }

    private double MeasureWeekHeight(double width)
    {
        var frame = Shell.BorderThickness;
        var margin = Expanded.Margin;
        WeekProjects.InvalidateMeasure();
        WeekBreakdown.Child.InvalidateMeasure();
        WeekBreakdown.InvalidateMeasure();
        WeekPage.InvalidateMeasure();
        WeekPage.Measure(new Size(Math.Max(0, width - frame.Left - frame.Right - margin.Left - margin.Right), double.PositiveInfinity));
        return Math.Ceiling(IslandHeaderRow.Height.Value + frame.Top + frame.Bottom + margin.Top + margin.Bottom + WeekPage.DesiredSize.Height + 3);
    }

    private static void Animate(System.Windows.Media.Animation.IAnimatable element, DependencyProperty property, double target, int ms, Action? finished = null)
    {
        var obj = (DependencyObject)element;
        var from = (double)obj.GetValue(property);
        obj.SetValue(property, target);
        if (ms == 0)
        {
            element.BeginAnimation(property, null);
            finished?.Invoke();
            return;
        }
        var animation = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        if (finished is not null)
            animation.Completed += (_, _) => finished();
        element.BeginAnimation(property, animation);
    }

    private void Blink()
    {
        nextBlink = DateTimeOffset.Now.AddSeconds(Random.Shared.Next(4, 10));
        var motion = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        motion.KeyFrames.Add(new EasingDoubleKeyFrame(.12, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        motion.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(185))));
        Lid.BeginAnimation(ScaleTransform.ScaleYProperty, motion);
    }

    private void UpdateEyes()
    {
        var next = MusicPlaying ? Options.Motion ? EyeMode.MusicMotion : EyeMode.MusicStill : EyeMode.Idle;
        if (eyeMode == next)
            return;

        eyeMode = next;
        Lid.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        EyeOpen.BeginAnimation(OpacityProperty, null);
        EyeHappy.BeginAnimation(OpacityProperty, null);
        EyeLook.BeginAnimation(TranslateTransform.YProperty, null);
        EyeLook.X = EyeLook.Y = 0;
        EyeOpen.Visibility = next == EyeMode.MusicStill ? Visibility.Collapsed : Visibility.Visible;
        EyeHappy.Visibility = next == EyeMode.Idle ? Visibility.Collapsed : Visibility.Visible;

        if (next == EyeMode.Idle)
            nextBlink = DateTimeOffset.Now.AddSeconds(3);
        if (next != EyeMode.MusicMotion)
            return;

        (int Time, double Value)[] open =
        [
            (0, 1), (370, 1), (520, 0), (820, 0), (1000, 1),
            (1560, 1), (1730, 0), (2090, 0), (2290, 1), (2600, 1)
        ];
        Lid.BeginAnimation(ScaleTransform.ScaleYProperty, EyeLoop(open.Select(frame => (frame.Time, .17 + .83 * frame.Value))));
        EyeOpen.BeginAnimation(OpacityProperty, EyeLoop(open));
        EyeHappy.BeginAnimation(OpacityProperty, EyeLoop(open.Select(frame => (frame.Time, 1 - frame.Value))));
        EyeLook.BeginAnimation(TranslateTransform.YProperty, EyeLoop(
            [(0, 0), (520, .8), (1000, -.65), (1560, 0), (1730, .8), (2290, -.65), (2600, 0)]));
    }

    private static DoubleAnimationUsingKeyFrames EyeLoop(IEnumerable<(int Time, double Value)> frames)
    {
        var motion = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        foreach (var (time, value) in frames)
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time)), ease));
        return motion;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Options.Motion && track?.Playing != true)
        {
            Point location = e.GetPosition(EyeOpen);
            EyeLook.X = Math.Clamp((location.X - 10) / 26, -2.2, 2.2);
            EyeLook.Y = Math.Clamp((location.Y - 6) / 12, -1.6, 1.6);
        }
    }

    private void OnMouseLeave(object sender, MouseEventArgs e) => EyeLook.X = EyeLook.Y = 0;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ExpandedView)
        {
            if (page is IslandPage.Overview or IslandPage.Music)
                SetPage(IslandPage.Compact);
            else
                ShowDashboard(sender, e);
            e.Handled = true;
        }
    }

    private void OpenSettings(object sender, RoutedEventArgs e) => ShowPortal();
    private void OpenOverview(object sender, RoutedEventArgs e)
    {
        if (page == IslandPage.Overview && MusicPlaying)
        {
            stayOnDashboard = false;
            SetPage(IslandPage.Music);
        }
        else
            ShowDashboard(sender, e);
    }

    private void ShowDashboard(object sender, RoutedEventArgs e)
    {
        stayOnDashboard = MusicPlaying;
        SetPage(IslandPage.Overview);
    }

    private void OpenPausedSpotify(object sender, RoutedEventArgs e)
    {
        if (HasSpotifyTrack)
            SetPage(IslandPage.Music);
    }

    private void OpenCodex(object sender, RoutedEventArgs e) => SetPage(IslandPage.Codex);
    private void OpenWeek(object sender, RoutedEventArgs e) => SetPage(IslandPage.Week);
    private void OpenSystem(object sender, RoutedEventArgs e) => SetPage(IslandPage.System);

    private void ShowPortal()
    {
        SetPage(IslandPage.Compact);
        if (portal is null)
        {
            portal = new Portal(this);
            portal.Closed += (_, _) => portal = null;
        }
        portal.Open();
    }

    private void UpdateFullscreen()
    {
        var fullscreen = Options.HideWhenFullscreen && !voiceActive && !converting && !draggingImage && DesktopStatus.IsFullscreen(Monitors.Selected(Options.Monitor));
        fullscreenTicks = fullscreen ? Math.Min(2, fullscreenTicks + 1) : 0;
        fullscreen = fullscreenTicks >= 2;
        if (fullscreen == hiddenForFullscreen)
            return;
        hiddenForFullscreen = fullscreen;
        if (fullscreen)
            Hide();
        else
        {
            Show();
            Place();
        }
    }

    private static string? DroppedImage(WpfDragEventArgs e) =>
        e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: 1 } files && ImageConversion.CanConvert(files[0])
            ? files[0] : null;

    private void OnDragOver(object sender, WpfDragEventArgs e)
    {
        var image = !converting && DroppedImage(e) is not null;
        e.Effects = image ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
        if (image != draggingImage)
        {
            draggingImage = image;
            RefreshLabels();
            ResizeIsland(animate: false);
        }
    }

    private void LeaveDrop(object sender, WpfDragEventArgs e)
    {
        if (!draggingImage)
            return;
        draggingImage = false;
        RefreshLabels();
        ResizeIsland(animate: false);
    }

    private async void ConvertDrop(object sender, WpfDragEventArgs e)
    {
        var file = DroppedImage(e);
        draggingImage = false;
        RefreshLabels();
        ResizeIsland(animate: false);
        e.Handled = true;
        if (converting || file is null || !File.Exists(file))
            return;
        converting = true;
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Converter imagem · primeira imagem de um arquivo animado",
                FileName = Path.GetFileNameWithoutExtension(file) + "-convertida",
                InitialDirectory = Path.GetDirectoryName(file),
                Filter = "Imagem PNG (*.png)|*.png|Imagem JPEG (*.jpg)|*.jpg",
                AddExtension = true, DefaultExt = ".png", OverwritePrompt = true
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var extension = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            if ((dialog.FilterIndex == 1 && extension != ".png") || (dialog.FilterIndex == 2 && extension is not (".jpg" or ".jpeg")))
                throw new IOException("A extensão do arquivo precisa corresponder ao formato escolhido.");
            await Task.Run(() => ImageConversion.Convert(file, dialog.FileName));
            conversionNotice = extension == ".png" ? "PNG salvo" : "JPEG salvo";
            conversionNoticeUntil = DateTimeOffset.Now.AddSeconds(6);
            RefreshLabels();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Windows.MessageBox.Show(this, $"A conversão falhou. {ex.Message}", "Converter imagem", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { converting = false; }
    }

    private void ShowCodexRequest(bool pending)
    {
        codexPending = pending;
        RefreshLabels();
        ResizeIsland(animate: true);
    }

    protected override void OnClosed(EventArgs e)
    {
        collapseTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        tick.Stop();
        ShutdownDictation();
        ShutdownDashboard();
        weatherCancellation.Cancel();
        weatherCancellation.Dispose();
        portal?.Close();
        base.OnClosed(e);
    }
}
