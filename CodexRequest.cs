using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Steve;

internal sealed record CodexRequest(JsonElement Id, string Method, JsonElement Data, string? ItemPreview, string Agent = "Codex")
{
    internal static string? Preview(JsonElement item) => CodexSession.ReadText(item, "type") switch
    {
        "commandExecution" => CodexSession.ReadText(item, "command"),
        "fileChange" when item.TryGetProperty("changes", out var changes) => changes.GetRawText(),
        _ => null
    };

    public FrameworkElement BuildReview(Action<object> respond, Action dismiss)
    {
        var isQuestion = Method == "item/tool/requestUserInput";
        var title = isQuestion ? $"O {Agent} tem uma pergunta" : $"Permitir ação do {Agent}?";
        var root = new DockPanel { Margin = new Thickness(2) };
        var header = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 7) };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var actions = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 7, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var later = new Button { Content = "Voltar", Padding = new Thickness(7, 4, 7, 4) };
        later.Click += (_, _) => dismiss();
        actions.Children.Add(later);

        void AddAction(string caption, Func<object> choose, bool enabled = true)
        {
            var button = new Button { Content = caption, IsEnabled = enabled, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(7, 4, 7, 4) };
            button.Click += (_, _) => respond(choose());
            actions.Children.Add(button);
        }

        if (isQuestion)
        {
            var input = new StackPanel();
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = input });
            var questions = new List<(string Id, Func<string?> Answer)>();
            if (Data.TryGetProperty("questions", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var id = CodexSession.ReadText(item, "id");
                    if (id is null)
                        continue;
                    input.Children.Add(new TextBlock { Text = CodexSession.ReadText(item, "question"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 4) });
                    if (item.TryGetProperty("isSecret", out var secret) && secret.ValueKind == JsonValueKind.True)
                    {
                        input.Children.Add(new TextBlock { Text = "Campo reservado a senhas ou chaves. Esta pergunta não aceita resposta pela Steve.", TextWrapping = TextWrapping.Wrap });
                        continue;
                    }
                    var options = item.TryGetProperty("options", out var list) && list.ValueKind == JsonValueKind.Array
                        ? list.EnumerateArray().Select(option => CodexSession.ReadText(option, "label")).Where(label => label is not null).ToArray() : [];
                    var other = item.TryGetProperty("isOther", out var custom) && custom.ValueKind == JsonValueKind.True;
                    if (options.Length > 0)
                    {
                        var combo = new ComboBox { IsEditable = other, ItemsSource = options, MinHeight = 28 };
                        input.Children.Add(combo);
                        questions.Add((id, () => combo.Text.Trim()));
                    }
                    else
                    {
                        var text = new TextBox { MaxLength = 30000 };
                        input.Children.Add(text);
                        questions.Add((id, () => text.Text.Trim()));
                    }
                }
            }
            AddAction("Enviar respostas", () => new
            {
                answers = questions.Select(question => (question.Id, Value: question.Answer())).Where(question => !string.IsNullOrEmpty(question.Value))
                    .ToDictionary(question => question.Id, question => new { answers = new[] { question.Value } })
            }, questions.Count > 0);
            AddAction("Pular", () => new { answers = new Dictionary<string, object>() });
        }
        else
        {
            var network = Data.TryGetProperty("networkApprovalContext", out var context)
                ? CodexSession.ReadText(context, "host") : null;
            var command = CodexSession.ReadText(Data, "command") ?? ItemPreview;
            if (Method == "steve/claude/requestApproval" && CodexSession.ReadText(Data, "tool") is { } tool &&
                Data.TryGetProperty("input", out var payload) && payload.ValueKind == JsonValueKind.Object)
                command = $"{tool}\n{JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true })}";
            var description = network is not null ? $"Destino de rede\n{network}" : command;
            if (CodexSession.ReadText(Data, "cwd") is { } cwd)
                description = $"Pasta de trabalho\n{cwd}\n\n{description}";
            if (Data.TryGetProperty("additionalPermissions", out var permissions) && permissions.ValueKind == JsonValueKind.Object)
                description += $"\n\nPermissões adicionais\n{permissions.GetRawText()}";
            if (CodexSession.ReadText(Data, "grantRoot") is { } grant)
                description += $"\n\nPasta solicitada\n{grant}";
            if (CodexSession.ReadText(Data, "reason") is { } reason)
                description = $"{reason}\n\n{description}";
            root.Children.Add(new TextBox
            {
                Text = description ?? $"O {Agent} não forneceu detalhes para revisar.",
                IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Top, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(3)
            });
            AddAction("Recusar", () => new { decision = "decline" });
            AddAction("Aprovar uma vez", () => new { decision = "accept" }, command is not null || network is not null);
        }
        return root;
    }
}
