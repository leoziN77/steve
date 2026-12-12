using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;

namespace Steve;

public partial class Island
{
    private readonly CancellationTokenSource dashboardLifetime = new();
    private readonly Dictionary<string, string> previews = new();
    private readonly Dictionary<string, CodexRequest> requests = new();
    private readonly HashSet<string> streamed = new();
    private IAgentSession? codex;
    private AgentProvider activeProvider;
    internal string AgentName => AgentCli.Name(codex is null ? Options.Agent : activeProvider);
    private bool connected;
    private bool busy;
    private bool reviewing;
    private string? reviewedRequestId;
    private readonly DesktopStatus desktop = new();
    private readonly DispatcherTimer systemTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Queue<double> cpuHistory = new();
    private readonly Queue<double> memoryHistory = new();
    private bool sampling;
    private bool loadingActivity;
    private WeekActivity[] activity = [];
    private DateTime? selectedWeek;
    private int projectPage;

    private sealed record ProgramRow(string Name, string Memory, string Details);

    private void InitializeDashboard()
    {
        systemTimer.Tick += (_, _) => _ = SampleSystemAsync();
        RefreshCodexFolder();
        RefreshAgentSelection();
    }

    internal void RefreshAgentSelection()
    {
        CodexTitle.Text = AgentName;
        AgentCardTitle.Text = AgentName;
        CodexPromptCue.Text = $"Pergunte ao {AgentName}…";
        System.Windows.Automation.AutomationProperties.SetName(AgentCardButton, $"Abrir {AgentName}");
        System.Windows.Automation.AutomationProperties.SetName(CodexPrompt, $"Mensagem para o {AgentName}");
        if (codex is null)
            CodexStatus.Text = Directory.Exists(Options.CodexWorkspace) ? $"Usa a autenticação do {AgentName} CLI." : "Escolha a pasta de trabalho para enviar.";
    }

    private void UpdateDashboard()
    {
        var visible = IsVisible && page is IslandPage.Overview or IslandPage.System;
        if (visible && !systemTimer.IsEnabled)
        {
            _ = SampleSystemAsync();
            systemTimer.Start();
        }
        else if (!visible)
            systemTimer.Stop();
    }

    private void ShutdownDashboard()
    {
        systemTimer.Stop();
        dashboardLifetime.Cancel();
        dashboardLifetime.Dispose();
        var session = codex;
        codex = null;
        session?.Dispose();
    }

    private async Task SampleSystemAsync()
    {
        if (sampling)
            return;
        sampling = true;
        try
        {
            var sample = await Task.Run(desktop.Sample, dashboardLifetime.Token);
            if (sample.Cpu is { } cpu)
            {
                CpuValue.Text = PreviewCpu.Text = $"{cpu:0}%";
                PreviewCpuMeter.Value = cpu;
                CpuGraph.Points = Plot(cpuHistory, cpu);
            }
            if (sample.TotalMemory > 0)
            {
                PreviewRam.Text = $"{sample.Memory:0}%";
                PreviewRamMeter.Value = sample.Memory;
                MemoryValue.Text = PreviewRam.Text;
                MemoryDetail.Text = $"RAM · {sample.UsedMemory / 1073741824.0:0.0} / {sample.TotalMemory / 1073741824.0:0.0} GB";
                MemoryGraph.Points = Plot(memoryHistory, sample.Memory);
            }
            ProgramRows.ItemsSource = sample.Programs.Select(program =>
            {
                var memory = $"{program.Memory / 1048576.0:0} MB";
                return new ProgramRow(program.Name, memory, $"{program.Name} · {memory} · {program.Cpu:0.0}% CPU");
            }).ToArray();
        }
        catch (OperationCanceledException) { }
        finally { sampling = false; }
    }

    private static PointCollection Plot(Queue<double> points, double value)
    {
        const int capacity = 32;
        points.Enqueue(value);
        if (points.Count > capacity)
            points.Dequeue();
        return new PointCollection(points.Select((percent, index) =>
            new Point((capacity - points.Count + index) * 280.0 / (capacity - 1), 45 - Math.Clamp(percent, 0, 100) * .44)));
    }

    private async void ReloadWeek(object sender, RoutedEventArgs e) => await LoadWeekAsync();

    private async Task LoadWeekAsync()
    {
        if (loadingActivity)
            return;
        loadingActivity = true;
        if (activity.Length == 0)
            SetWeekStatus("Lendo o resumo local…");
        var cancellation = dashboardLifetime.Token;
        try
        {
            activity = await Task.Run(() => WeeklyActivity.Read(cancellation), cancellation);
            PreviewWeek.Text = activity.Last().Turns.ToString("N0", Portuguese);
            var week = activity.FirstOrDefault(item => item.Start == selectedWeek) ?? activity.Last();
            ShowWeek(week);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            SetWeekStatus("Não foi possível ler o histórico local do Codex.");
        }
        finally { loadingActivity = false; }
    }

    private void ChangeWeek(object sender, RoutedEventArgs e)
    {
        var current = Array.FindIndex(activity, week => week.Start == selectedWeek);
        if (current >= 0 && sender is System.Windows.Controls.Button { Tag: string direction } && int.TryParse(direction, out var step))
            ShowWeek(activity[Math.Clamp(current + step, 0, activity.Length - 1)]);
    }

    private void ShowWeek(WeekActivity week)
    {
        if (selectedWeek != week.Start)
            projectPage = 0;
        selectedWeek = week.Start;
        var index = Array.FindIndex(activity, item => item.Start == week.Start);
        PreviousWeek.IsEnabled = index > 0;
        NextWeek.IsEnabled = index >= 0 && index < activity.Length - 1;
        WeekPeriod.Text = $"{week.Start:dd/MM} – {week.Start.AddDays(6):dd/MM}";
        var turns = week.Turns;
        WeekCount.Text = turns.ToString("N0", Portuguese);
        WeekCountLabel.Text = turns == 1 ? "solicitação" : "solicitações";
        WeekSessions.Text = week.Sessions.ToString("N0", Portuguese);
        WeekSessionsLabel.Text = week.Sessions == 1 ? "conversa" : "conversas";
        WeekBreakdown.Visibility = Visibility.Visible;
        WeekStatus.Visibility = Visibility.Collapsed;
        ShowProjects(week);
    }

    private void ChangeProjects(object sender, RoutedEventArgs e)
    {
        var week = activity.FirstOrDefault(item => item.Start == selectedWeek);
        if (week is null || sender is not System.Windows.Controls.Button { Tag: string direction } || !int.TryParse(direction, out var step))
            return;
        projectPage += step;
        ShowProjects(week);
    }

    private void ShowProjects(WeekActivity week)
    {
        var area = Monitors.WorkAreaInDips(Monitors.Selected(Options.Monitor));
        var perPage = area.Height < 520 || area.Width < 400 ? 3 : 5;
        var pages = Math.Max(1, (week.Projects.Length + perPage - 1) / perPage);
        projectPage = Math.Clamp(projectPage, 0, pages - 1);
        WeekProjectsEmpty.Visibility = week.Projects.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var projects = week.Projects.Skip(projectPage * perPage).Take(perPage).ToArray();
        WeekProjects.ItemsSource = projects;
        WeekProjects.Height = projects.Length * 20;
        ProjectNavigation.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        ProjectPageLabel.Text = $"{projectPage + 1} / {pages}";
        PreviousProjects.IsEnabled = projectPage > 0;
        NextProjects.IsEnabled = projectPage < pages - 1;
        if (page == IslandPage.Week)
            Dispatcher.BeginInvoke(() =>
            {
                if (page == IslandPage.Week)
                    ResizeIsland(animate: true);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SetWeekStatus(string text)
    {
        WeekStatus.Text = text;
        WeekStatus.Visibility = Visibility.Visible;
        if (page == IslandPage.Week)
            Dispatcher.BeginInvoke(() =>
            {
                if (page == IslandPage.Week)
                    ResizeIsland(animate: true);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void BrowseCodex(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog { Title = $"Pasta de trabalho do {AgentName}" };
        if (Directory.Exists(Options.CodexWorkspace))
            picker.InitialDirectory = Options.CodexWorkspace;
        if (picker.ShowDialog(this) != true)
            return;
        Options.CodexWorkspace = picker.FolderName;
        RefreshCodexFolder();
        CodexStatus.Text = "Pasta selecionada · pode enviar sua pergunta.";
        try { Options.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CodexStatus.Text = "A pasta selecionada vale até fechar a Steve.";
        }
        CodexPrompt.Focus();
    }

    private void RefreshCodexFolder()
    {
        var directory = Options.CodexWorkspace;
        var name = Directory.Exists(directory) ? new DirectoryInfo(directory!).Name : null;
        CodexBrowse.Content = name is null ? "Escolher pasta" : name.Length > 28 ? name[..28] + "…" : name;
        CodexBrowse.ToolTip = string.IsNullOrWhiteSpace(directory) ? "Escolher a pasta de trabalho" : directory;
    }

    private async void ConnectCodex(object sender, RoutedEventArgs e)
    {
        if (codex is not null)
        {
            if (connected)
                Disconnect("Conversa encerrada.");
            return;
        }
        await StartCodexAsync();
    }

    private async Task<bool> StartCodexAsync()
    {
        var directory = Options.CodexWorkspace;
        if (directory is null || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
        {
            CodexStatus.Text = "Clique em Escolher pasta para enviar sua pergunta.";
            return false;
        }

        activeProvider = Options.Agent;
        var session = AgentCli.Create(activeProvider);
        var agent = AgentCli.Name(activeProvider);
        codex = session;
        session.Message += item => Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(codex, session))
                ReceiveCodex(item);
        });
        session.Ended += () => Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(codex, session) && connected)
                Disconnect($"A conexão com o {agent} foi encerrada.");
        });
        CodexConnect.IsEnabled = false;
        CodexBrowse.IsEnabled = false;
        CodexStatus.Text = $"Abrindo o {agent} local…";
        UpdateComposer();
        try
        {
            await session.ConnectAsync(directory);
            if (!ReferenceEquals(codex, session))
                return false;
            connected = true;
            CodexConnect.Content = "Encerrar";
            CodexConnect.IsEnabled = true;
            CodexOutput.Clear();
            UpdateConversationDisplay();
            CodexStatus.Text = $"Conectado · o {agent} pode editar arquivos na pasta escolhida.";
            UpdateComposer();
            if (page == IslandPage.Codex)
                CodexPrompt.Focus();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ReferenceEquals(codex, session))
                Disconnect(ex is OperationCanceledException ? $"O {agent} encerrou antes de conectar." : ex.Message);
            return false;
        }
    }

    private void Disconnect(string status)
    {
        var session = codex;
        codex = null;
        session?.Dispose();
        connected = busy = false;
        requests.Clear();
        previews.Clear();
        streamed.Clear();
        UpdateRequestState();
        CodexConnect.IsEnabled = true;
        CodexConnect.Content = "Conectar";
        CodexBrowse.IsEnabled = true;
        RefreshAgentSelection();
        CodexStatus.Text = status;
        UpdateComposer();
    }

    private async void SendCodex(object sender, RoutedEventArgs e) => await SendAsync();

    private async void CodexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            return;
        e.Handled = true;
        await SendAsync();
    }

    private async Task SendAsync()
    {
        var text = CodexPrompt.Text.Trim();
        if (busy || text.Length == 0 || reviewedRequestId is not null || codex is not null && !connected)
            return;
        if (codex is null && !await StartCodexAsync())
            return;
        if (codex is not { } session || !connected || Options.CodexWorkspace is not { } directory)
            return;
        busy = true;
        if (CodexPrompt.Text.Trim() == text)
            CodexPrompt.Clear();
        UpdateComposer();
        CodexStatus.Text = $"{AgentName} trabalhando…";
        AppendCodex($"\nVocê\n{text}\n\n{AgentName}\n");
        try
        {
            await session.SendAsync(text);
            if (session.ThreadId is { } thread)
            {
                try { WeeklyActivity.Record(directory, thread); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ReferenceEquals(codex, session))
            {
                busy = false;
                CodexStatus.Text = ex.Message;
                if (string.IsNullOrWhiteSpace(CodexPrompt.Text))
                    CodexPrompt.Text = text;
                UpdateComposer();
            }
        }
    }

    private async void ReceiveCodex(JsonElement message)
    {
        if (codex is not { } session || !message.TryGetProperty("params", out var data) || data.ValueKind != JsonValueKind.Object)
            return;
        var method = CodexSession.ReadText(message, "method");
        var itemId = CodexSession.ReadText(data, "itemId") ?? "";
        if (message.TryGetProperty("id", out var id))
        {
            if (method is "item/commandExecution/requestApproval" or "item/fileChange/requestApproval" or "item/tool/requestUserInput" or "steve/claude/requestApproval")
            {
                var preview = previews.GetValueOrDefault(itemId);
                requests[id.GetRawText()] = new CodexRequest(id, method, data, preview, AgentName);
                UpdateRequestState();
            }
            else
            {
                try { await session.UnsupportedAsync(id); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
            }
            return;
        }

        switch (method)
        {
            case "item/started" when data.TryGetProperty("item", out var started):
                var startedId = CodexSession.ReadText(started, "id");
                if (startedId is not null && CodexRequest.Preview(started) is { } preview)
                    previews[startedId] = preview;
                break;
            case "item/agentMessage/delta" when CodexSession.ReadText(data, "delta") is { } delta:
                streamed.Add(itemId);
                AppendCodex(delta);
                break;
            case "item/completed" when data.TryGetProperty("item", out var completed):
                var finishedId = CodexSession.ReadText(completed, "id") ?? "";
                if (CodexSession.ReadText(completed, "type") == "agentMessage")
                {
                    if (!streamed.Remove(finishedId) && CodexSession.ReadText(completed, "text") is { } text)
                        AppendCodex(text);
                    AppendCodex("\n");
                }
                previews.Remove(finishedId);
                break;
            case "serverRequest/resolved" when data.TryGetProperty("requestId", out var requestId):
                if (requests.Remove(requestId.GetRawText()))
                    UpdateRequestState();
                break;
            case "turn/completed" when data.TryGetProperty("turn", out var turn):
                busy = false;
                CodexStatus.Text = turn.TryGetProperty("error", out var error) && CodexSession.ReadText(error, "message") is { } explanation
                    ? explanation : "Pronto para a próxima mensagem.";
                UpdateComposer();
                break;
        }
    }

    private void ReviewCodex(object sender, RoutedEventArgs e)
    {
        if (reviewing || codex is not { } session || requests.Values.FirstOrDefault() is not { } request)
            return;
        reviewedRequestId = request.Id.GetRawText();
        CodexReviewHost.Content = request.BuildReview(result => _ = RespondToCodexAsync(session, request, result), CloseReview);
        UpdateConversationDisplay();
    }

    private async Task RespondToCodexAsync(IAgentSession session, CodexRequest request, object result)
    {
        if (reviewing || !ReferenceEquals(codex, session) || !requests.ContainsKey(request.Id.GetRawText()))
            return;
        reviewing = true;
        CodexReviewHost.IsEnabled = false;
        try
        {
            await session.RespondAsync(request.Id, result);
            if (!ReferenceEquals(codex, session))
                return;
            requests.Remove(request.Id.GetRawText());
            UpdateRequestState();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { CodexStatus.Text = ex.Message; }
        finally
        {
            reviewing = false;
            CodexReviewHost.IsEnabled = true;
        }
    }

    private void CloseReview()
    {
        reviewedRequestId = null;
        CodexReviewHost.Content = null;
        UpdateConversationDisplay();
    }

    private void UpdateConversationDisplay()
    {
        var inReview = reviewedRequestId is not null;
        CodexReviewHost.Visibility = inReview ? Visibility.Visible : Visibility.Collapsed;
        CodexReview.Visibility = !inReview && requests.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        CodexOutput.Visibility = !inReview && CodexOutput.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CodexEmpty.Visibility = !inReview && CodexOutput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateComposer();
    }

    private void UpdateRequestState()
    {
        var pending = requests.Count > 0;
        if (reviewedRequestId is not null && !requests.ContainsKey(reviewedRequestId))
            CloseReview();
        else
            UpdateConversationDisplay();
        if (pending)
            CodexStatus.Text = $"{AgentName} aguardando sua resposta.";
        else if (busy)
            CodexStatus.Text = $"{AgentName} trabalhando…";
        ShowCodexRequest(pending);
    }

    private void OnPromptChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (CodexPromptCue is not null)
            UpdateComposer();
    }

    private void UpdateComposer()
    {
        var hasPrompt = !string.IsNullOrWhiteSpace(CodexPrompt.Text);
        CodexPromptCue.Visibility = CodexPrompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CodexSend.IsEnabled = hasPrompt && !busy && (codex is null || connected) && reviewedRequestId is null;
        PreviewCodex.Text = requests.Count > 0 ? "Aguardando você" : busy ? "Trabalhando" : connected ? "Continuar" : "Perguntar";
    }

    private void AppendCodex(string text)
    {
        const int limit = 150_000;
        if (CodexOutput.Text.Length > limit)
            CodexOutput.Text = CodexOutput.Text[50_000..];
        CodexOutput.AppendText(text);
        UpdateConversationDisplay();
        CodexOutput.ScrollToEnd();
    }

}
