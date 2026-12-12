using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using SelectionChangedEventArgs = System.Windows.Controls.SelectionChangedEventArgs;

namespace Steve;

public partial class Portal : Window
{
    private readonly Island island;
    private readonly CancellationTokenSource lifetime = new();
    private bool loadingDisplays;
    private bool initialized;
    private bool refreshingMicrophones;
    private MicrophoneInput? microphoneTest;
    private readonly DispatcherTimer microphoneTimer = new() { Interval = TimeSpan.FromMilliseconds(55) };
    private DateTimeOffset microphoneTestEnds;
    private float microphonePeak;

    private Preferences Options => island.Options;

    internal Portal(Island island)
    {
        this.island = island;
        InitializeComponent();
        ClockOption.IsChecked = Options.Clock;
        DateOption.IsChecked = Options.Date;
        WeatherOption.IsChecked = Options.Weather;
        MotionOption.IsChecked = Options.Motion;
        FullscreenOption.IsChecked = Options.HideWhenFullscreen;
        SpotifyOption.IsChecked = Options.Spotify;
        AlbumOption.IsChecked = Options.AlbumColors;
        AlbumOption.IsEnabled = Options.Spotify;
        Offset.Value = Math.Clamp(Options.Offset, 0, 72);
        AgentList.SelectedIndex = Options.Agent == AgentProvider.Claude ? 1 : 0;
        DictationOption.IsChecked = Options.Dictation;
        DictationKeys.ItemsSource = new[] { "Ctrl esquerdo", "Ctrl direito", "Alt esquerdo", "Alt direito" };
        DictationLanguages.ItemsSource = new[] { "Português", "English", "Español" };
        DictationKeys.SelectedIndex = Math.Clamp((int)Options.DictationShortcut, 0, 3);
        DictationLanguages.SelectedIndex = Options.DictationLanguage switch { "en" => 1, "es" => 2, _ => 0 };
        AddAppearanceChoices();
        initialized = true;
        RefreshDisplays();
        RefreshCity();
        RefreshSpotify();
        RefreshWeather();
        OffsetLabel.Text = $"Distância do topo · {Offset.Value:0}";
        RefreshStartup();
        RefreshAgentInstructions();
        RefreshDictation();
        microphoneTimer.Tick += (_, _) => RefreshMicrophoneMeter();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
                StopMicrophoneTest();
            else if (Tabs.SelectedItem == DictationTab)
                RefreshMicrophones();
        };
        FloatingWindow.Configure(this);
    }

    private void AddAppearanceChoices()
    {
        foreach (var (name, color) in Island.AccentThemes)
        {
            var choice = new System.Windows.Controls.RadioButton
            {
                GroupName = "SteveAccent", Style = (Style)FindResource("PillChoice"), Padding = new Thickness(5),
                ToolTip = name, IsChecked = Options.AccentTheme == name,
                Content = new System.Windows.Shapes.Ellipse { Width = 19, Height = 19, Fill = new SolidColorBrush(color) }
            };
            System.Windows.Automation.AutomationProperties.SetName(choice, name);
            choice.Click += (_, _) => { Options.AccentTheme = name; SaveOptions(); };
            AccentChoices.Children.Add(choice);
        }

        foreach (var seconds in new[] { 3, 5, 7, 0 })
        {
            var choice = new System.Windows.Controls.RadioButton
            {
                GroupName = "SteveCollapse", Style = (Style)FindResource("PillChoice"), Padding = new Thickness(12, 5, 12, 5),
                Content = seconds == 0 ? "Nunca" : $"{seconds} s", IsChecked = Options.AutoCollapseSeconds == seconds
            };
            choice.Click += (_, _) => { Options.AutoCollapseSeconds = seconds; SaveOptions(); };
            CollapseChoices.Children.Add(choice);
        }
    }

    private void SelectAgent(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || AgentList.SelectedIndex < 0)
            return;
        Options.Agent = AgentList.SelectedIndex == 1 ? AgentProvider.Claude : AgentProvider.Codex;
        island.RefreshAgentSelection();
        AgentCheckStatus.Text = "";
        RefreshAgentInstructions();
        SaveOptions();
    }

    private void RefreshAgentInstructions() => AgentInstructions.Text = Options.Agent == AgentProvider.Claude
        ? "Configure a Claude Console ou um provedor compatível no Claude Code CLI. A escolha vale para a próxima conversa."
        : "Faça login no terminal com codex login. A escolha vale para a próxima conversa.";

    private async void CheckAgent(object sender, RoutedEventArgs e)
    {
        var provider = Options.Agent;
        CheckAgentButton.IsEnabled = false;
        AgentCheckStatus.Text = $"Verificando {AgentCli.Name(provider)}…";
        try
        {
            var ready = await AgentCli.IsSignedInAsync(provider, lifetime.Token);
            if (Options.Agent == provider)
                AgentCheckStatus.Text = ready ? $"{AgentCli.Name(provider)} pronto para usar na ilha."
                    : provider == AgentProvider.Claude ? "Configure o acesso por API ou provedor no Claude Code CLI." : "Faça login com codex login.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Options.Agent == provider)
                AgentCheckStatus.Text = ex.Message;
        }
        finally { CheckAgentButton.IsEnabled = true; }
    }

    private void SetDictation(object sender, RoutedEventArgs e)
    {
        if (!initialized)
            return;
        Options.Dictation = DictationOption.IsChecked == true;
        Options.DictationShortcut = (DictationKey)Math.Clamp(DictationKeys.SelectedIndex, 0, 3);
        Options.DictationLanguage = DictationLanguages.SelectedIndex switch { 1 => "en", 2 => "es", _ => "pt" };
        island.ApplyDictationSettings();
        SaveOptions();
    }

    internal void RefreshDictation() => DictationStatus.Text = island.DictationInfo;

    private void ReloadMicrophones(object sender, RoutedEventArgs e) => RefreshMicrophones();

    private void RefreshMicrophones()
    {
        StopMicrophoneTest();
        refreshingMicrophones = true;
        try
        {
            var options = MicrophoneInput.List().ToList();
            var choice = options.FirstOrDefault(option => string.Equals(option.Id, Options.DictationMicrophone, StringComparison.OrdinalIgnoreCase));
            if (choice is null)
            {
                choice = new MicrophoneChoice(Options.DictationMicrophone, "Microfone salvo desconectado");
                options.Add(choice);
            }
            DictationMicrophones.ItemsSource = options;
            DictationMicrophones.SelectedItem = choice;
            MicrophoneStatus.Text = options.Count == 1 ? "O Windows não detectou um microfone ativo." : "";
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            MicrophoneStatus.Text = "Não foi possível listar os microfones. Confira as entradas de som do Windows.";
        }
        finally { refreshingMicrophones = false; }
    }

    private void SelectMicrophone(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || refreshingMicrophones || DictationMicrophones.SelectedItem is not MicrophoneChoice selected)
            return;
        StopMicrophoneTest();
        Options.DictationMicrophone = selected.Id;
        island.ApplyDictationSettings();
        SaveOptions();
    }

    private void TestMicrophone(object sender, RoutedEventArgs e)
    {
        if (microphoneTest is not null)
        {
            StopMicrophoneTest();
            MicrophoneStatus.Text = "Teste encerrado.";
            return;
        }

        try
        {
            var input = new MicrophoneInput(Options.DictationMicrophone);
            microphoneTest = input;
            input.Ended += message => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(microphoneTest, input))
                    return;
                StopMicrophoneTest();
                MicrophoneStatus.Text = message;
            });
            input.Start();
            microphonePeak = 0;
            microphoneTestEnds = DateTimeOffset.Now.AddSeconds(6);
            microphoneTimer.Start();
            TestMicrophoneButton.Content = "Parar teste";
            MicrophoneStatus.Text = $"Fale para verificar o nível · {input.Name}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StopMicrophoneTest();
            MicrophoneStatus.Text = ex is InvalidOperationException ? ex.Message :
                "Não foi possível abrir o microfone. Confira o acesso de aplicativos da área de trabalho no Windows.";
        }
    }

    private void RefreshMicrophoneMeter()
    {
        if (microphoneTest is not { } input)
            return;
        MicrophoneLevel.Value = input.Level;
        microphonePeak = Math.Max(microphonePeak, input.Level);
        if (DateTimeOffset.Now < microphoneTestEnds)
            return;
        StopMicrophoneTest();
        MicrophoneStatus.Text = microphonePeak >= .05f ? "O nível de entrada respondeu neste microfone." :
            "Nenhum sinal de voz detectado. Confira o volume ou tente outra entrada.";
    }

    private void StopMicrophoneTest()
    {
        microphoneTimer.Stop();
        var input = microphoneTest;
        microphoneTest = null;
        input?.Dispose();
        if (TestMicrophoneButton is not null)
        {
            TestMicrophoneButton.Content = "Testar microfone";
            MicrophoneLevel.Value = 0;
        }
    }

    internal void RefreshDisplays()
    {
        loadingDisplays = true;
        try
        {
            var available = Monitors.All();
            DisplayList.ItemsSource = available;
            var actual = Monitors.Selected(Options.Monitor);
            DisplayList.SelectedItem = available.FirstOrDefault(display => display.Screen.DeviceName == actual.DeviceName);
            DisplayStatus.Text = Options.Monitor is not null && Options.Monitor != actual.DeviceName
                ? "Monitor salvo desconectado. A ilha está no principal até ele voltar."
                : available.Length == 1 ? "O Windows detectou um monitor." : $"O Windows detectou {available.Length} monitores.";
        }
        finally { loadingDisplays = false; }
    }

    private void DisplaySelected(object sender, SelectionChangedEventArgs e)
    {
        if (loadingDisplays || DisplayList.SelectedItem is not Display display)
            return;
        Options.Monitor = display.Screen.DeviceName;
        SaveOptions();
        RefreshDisplays();
    }

    private void AdjustOffset(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!initialized)
            return;
        Options.Offset = (int)e.NewValue;
        OffsetLabel.Text = $"Distância do topo · {Options.Offset}";
        SaveOptions();
    }

    private void ChangeOptions(object sender, RoutedEventArgs e)
    {
        Options.Clock = ClockOption.IsChecked == true;
        Options.Date = DateOption.IsChecked == true;
        Options.Weather = WeatherOption.IsChecked == true;
        Options.Motion = MotionOption.IsChecked == true;
        Options.HideWhenFullscreen = FullscreenOption.IsChecked == true;
        Options.Spotify = SpotifyOption.IsChecked == true;
        Options.AlbumColors = AlbumOption.IsChecked == true;
        AlbumOption.IsEnabled = Options.Spotify;
        SaveOptions();
    }

    private void RefreshStartup()
    {
        try { StartupOption.IsChecked = WindowsStartup.Enabled(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartupOption.IsEnabled = false;
            StartupStatus.Text = "O Windows não disponibilizou a configuração de inicialização.";
        }
    }

    private void ToggleStartup(object sender, RoutedEventArgs e)
    {
        try
        {
            var enabled = StartupOption.IsChecked == true;
            WindowsStartup.SetEnabled(enabled);
            StartupStatus.Text = enabled ? "A ilha vai abrir recolhida quando você entrar no Windows."
                : "A Steve vai abrir quando você iniciar o aplicativo.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            RefreshStartup();
            StartupStatus.Text = ex.Message;
        }
    }

    private void SaveOptions()
    {
        island.ApplyOptions();
        try { Options.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Windows.MessageBox.Show(this, "O Windows impediu que a Steve salvasse as configurações. Elas valem até fechar o aplicativo.",
                "Configurações da Steve", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void RefreshSpotify() => SpotifyStatus.Text = island.SpotifyInfo;
    internal void RefreshWeather()
    {
        WeatherDetails.Text = island.WeatherInfo;
        WeatherDetails.Visibility = island.WeatherInfo.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshCity()
    {
        CitySetting.Text = Options.City is { } city ? $"Cidade · {city}" : "Busque sua cidade para ver a temperatura e usar o fuso local.";
        ClearCity.IsEnabled = Options.City is not null;
    }

    private void RemoveCity(object sender, RoutedEventArgs e)
    {
        Options.City = null;
        CityQuery.Clear();
        CityResults.ItemsSource = null;
        CityStatus.Text = "";
        SaveOptions();
        RefreshCity();
    }

    private async void SearchCity(object sender, RoutedEventArgs e) => await SearchAsync();

    private async void CityKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await SearchAsync();
    }

    private async Task SearchAsync()
    {
        if (!SearchButton.IsEnabled)
            return;
        var query = CityQuery.Text.Trim();
        if (query.Length < 2)
        {
            CityStatus.Text = "Digite pelo menos duas letras.";
            return;
        }
        SearchButton.IsEnabled = false;
        CityResults.ItemsSource = null;
        CityStatus.Text = "Buscando no Open-Meteo…";
        try
        {
            var results = await WeatherService.SearchAsync(query, lifetime.Token);
            CityStatus.Text = results.Length == 0 ? "Nenhuma cidade encontrada." : "Selecione sua cidade.";
            CityResults.ItemsSource = results;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            CityStatus.Text = "A consulta ao Open-Meteo falhou. Tente novamente.";
        }
        finally { SearchButton.IsEnabled = true; }
    }

    private void CitySelected(object sender, SelectionChangedEventArgs e)
    {
        if (CityResults.SelectedItem is not City city)
            return;
        Options.City = city;
        CityResults.ItemsSource = null;
        CityStatus.Text = "";
        SaveOptions();
        RefreshCity();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    internal void Open()
    {
        if (IsVisible)
        {
            Activate();
            return;
        }

        var motion = Options.Motion;
        PortalSurface.BeginAnimation(OpacityProperty, null);
        PortalSurface.Opacity = motion ? 0 : 1;
        _ = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        Monitors.Place(this, Monitors.Selected(Options.Monitor), 0, center: true);
        Show();

        if (motion)
        {
            PortalSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized && ReferenceEquals(e.Source, Tabs))
        {
            if (Tabs.SelectedItem == DictationTab)
                RefreshMicrophones();
            else
                StopMicrophoneTest();
        }
        if (!initialized || !Options.Motion || !ReferenceEquals(e.Source, Tabs)
            || Tabs.Template.FindName("PART_SelectedContentHost", Tabs) is not FrameworkElement content)
            return;

        var slide = content.RenderTransform as TranslateTransform ?? new TranslateTransform();
        content.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
        content.BeginAnimation(OpacityProperty, new DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(165)) { FillBehavior = FillBehavior.Stop });
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
            Hide();
    }

    private void ClosePortal(object sender, RoutedEventArgs e) => Close();
    private void MinimizePortal(object sender, RoutedEventArgs e) => Hide();
    private void QuitSteve(object sender, RoutedEventArgs e) => island.Close();

    protected override void OnClosed(EventArgs e)
    {
        StopMicrophoneTest();
        lifetime.Cancel();
        lifetime.Dispose();
        base.OnClosed(e);
    }
}
