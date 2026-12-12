using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Steve;

internal sealed class ClaudeSession : IAgentSession
{
    private readonly CancellationTokenSource closed = new();
    private readonly SemaphoreSlim writeGate = new(1);
    private readonly ConcurrentDictionary<string, JsonElement> approvals = new();
    private readonly TaskCompletionSource<bool> initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string initializationId = Guid.NewGuid().ToString("N");
    private Process? process;
    private string? messageId;
    private bool receivedText;
    private int disposed;

    public event Action<JsonElement>? Message;
    public event Action? Ended;
    public string ThreadId { get; } = Guid.NewGuid().ToString();

    public async Task ConnectAsync(string directory)
    {
        if (!await AgentCli.IsSignedInAsync(AgentProvider.Claude, closed.Token))
            throw new InvalidOperationException("Configure uma chave da Claude Console ou um provedor compatível no Claude Code CLI.");
        closed.Token.ThrowIfCancellationRequested();
        var info = AgentCli.StartInfo(AgentProvider.Claude, directory, "--print", "--verbose", "--input-format", "stream-json",
            "--output-format", "stream-json", "--include-partial-messages", "--permission-mode", "default",
            "--permission-prompt-tool", "stdio", "--await-initialize", "--session-id", ThreadId, "--no-session-persistence");
        var started = Process.Start(info) ?? throw new InvalidOperationException("O Claude Code não abriu.");
        process = started;
        started.ErrorDataReceived += (_, _) => { };
        started.BeginErrorReadLine();
        _ = Task.Run(() => ReadAsync(started));
        await WriteAsync(new { type = "control_request", request_id = initializationId, request = new { subtype = "initialize" } });
        await initialized.Task.WaitAsync(TimeSpan.FromSeconds(35), closed.Token);
    }

    public Task SendAsync(string text) => WriteAsync(new
    {
        type = "user",
        message = new { role = "user", content = new[] { new { type = "text", text } } },
        parent_tool_use_id = (string?)null,
        session_id = ThreadId
    });

    public async Task RespondAsync(JsonElement id, object result)
    {
        var key = id.GetString() ?? "";
        if (!approvals.TryGetValue(key, out var request))
            return;
        var decision = JsonSerializer.SerializeToElement(result);
        object response = new { behavior = "deny", message = "A pessoa recusou ou pulou a solicitação na Steve." };
        if (Property(request, "input") is { ValueKind: JsonValueKind.Object } input)
        {
            if (CodexSession.ReadText(request, "tool_name") == "AskUserQuestion")
            {
                var answers = new JsonObject();
                if (Property(decision, "answers") is { ValueKind: JsonValueKind.Object } submitted)
                {
                    foreach (var answer in submitted.EnumerateObject())
                    {
                        var values = Property(answer.Value, "answers");
                        if (values.ValueKind == JsonValueKind.Array && values.GetArrayLength() > 0 && values[0].ValueKind == JsonValueKind.String)
                            answers[answer.Name] = values[0].GetString();
                    }
                }
                if (answers.Count > 0)
                {
                    var updated = JsonNode.Parse(input.GetRawText())!.AsObject();
                    updated["answers"] = answers;
                    response = new { behavior = "allow", updatedInput = updated };
                }
            }
            else if (CodexSession.ReadText(decision, "decision") == "accept")
                response = new { behavior = "allow", updatedInput = input };
        }
        await ReplyAsync(key, response);
        approvals.TryRemove(key, out _);
    }

    public Task UnsupportedAsync(JsonElement id) => ControlErrorAsync(id.GetString() ?? "");

    private Task ReplyAsync(string id, object result) =>
        WriteAsync(new { type = "control_response", response = new { subtype = "success", request_id = id, response = result } });

    private Task ControlErrorAsync(string id) =>
        WriteAsync(new { type = "control_response", response = new { subtype = "error", request_id = id, error = "Solicitação não suportada pela Steve." } });

    private async Task WriteAsync(object message)
    {
        var stream = process?.StandardInput ?? throw new IOException("A conexão com o Claude está fechada.");
        await writeGate.WaitAsync(closed.Token).ConfigureAwait(false);
        try
        {
            await stream.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), closed.Token).ConfigureAwait(false);
            await stream.FlushAsync(closed.Token).ConfigureAwait(false);
        }
        finally { writeGate.Release(); }
    }

    private async Task ReadAsync(Process started)
    {
        try
        {
            while (await started.StandardOutput.ReadLineAsync(closed.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                using var json = JsonDocument.Parse(line);
                await HandleAsync(json.RootElement).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        finally
        {
            initialized.TrySetException(new IOException("O Claude Code encerrou antes de iniciar a sessão."));
            closed.Cancel();
            Ended?.Invoke();
        }
    }

    private async Task HandleAsync(JsonElement item)
    {
        switch (CodexSession.ReadText(item, "type"))
        {
            case "control_response":
                var reply = Property(item, "response");
                if (CodexSession.ReadText(reply, "request_id") == initializationId)
                {
                    if (CodexSession.ReadText(reply, "subtype") == "success")
                        initialized.TrySetResult(true);
                    else
                        initialized.TrySetException(new InvalidOperationException(CodexSession.ReadText(reply, "error") ?? "O Claude recusou a conexão."));
                }
                break;
            case "control_request" when CodexSession.ReadText(item, "request_id") is { } id:
                var request = Property(item, "request");
                if (CodexSession.ReadText(request, "subtype") != "can_use_tool")
                    await ControlErrorAsync(id);
                else
                {
                    approvals[id] = request.Clone();
                    if (CodexSession.ReadText(request, "tool_name") == "AskUserQuestion")
                        Publish("item/tool/requestUserInput", new { questions = Questions(Property(request, "input")) }, id);
                    else
                        Publish("steve/claude/requestApproval", new
                        {
                            tool = CodexSession.ReadText(request, "tool_name"),
                            reason = CodexSession.ReadText(request, "decision_reason"),
                            input = Property(request, "input").Clone()
                        }, id);
                }
                break;
            case "control_cancel_request" when CodexSession.ReadText(item, "request_id") is { } canceled:
                Resolve(canceled);
                break;
            case "stream_event" when CodexSession.ReadText(item, "parent_tool_use_id") is null:
                var change = Property(item, "event");
                switch (CodexSession.ReadText(change, "type"))
                {
                    case "message_start":
                        messageId = CodexSession.ReadText(Property(change, "message"), "id");
                        break;
                    case "content_block_delta" when messageId is not null && CodexSession.ReadText(Property(change, "delta"), "text") is { } delta:
                        Publish("item/agentMessage/delta", new { itemId = messageId, delta });
                        break;
                }
                break;
            case "assistant" when CodexSession.ReadText(item, "parent_tool_use_id") is null:
                var message = Property(item, "message");
                var content = Property(message, "content");
                if (content.ValueKind != JsonValueKind.Array)
                    break;
                var text = string.Join("\n", content.EnumerateArray().Select(block => CodexSession.ReadText(block, "text")).Where(value => value is not null));
                if (text.Length > 0)
                    PublishMessage(CodexSession.ReadText(message, "id") ?? messageId, text);
                break;
            case "result":
                var failed = Property(item, "is_error").ValueKind == JsonValueKind.True;
                var answer = CodexSession.ReadText(item, "result");
                if (!failed && !receivedText && answer is { Length: > 0 })
                    PublishMessage(null, answer);
                var errors = Property(item, "errors");
                var error = failed ? answer ?? (errors.ValueKind == JsonValueKind.Array
                    ? string.Join(" ", errors.EnumerateArray().Select(value => value.ToString())) : null) : null;
                foreach (var pending in approvals.Keys)
                    Resolve(pending);
                Publish("turn/completed", new { turn = new { error = failed ? new { message = error ?? "O Claude não concluiu a solicitação." } : null } });
                receivedText = false;
                messageId = null;
                break;
        }
    }

    private static object[] Questions(JsonElement input)
    {
        var questions = Property(input, "questions");
        if (questions.ValueKind != JsonValueKind.Array)
            return [];
        return questions.EnumerateArray().Where(question => CodexSession.ReadText(question, "question") is not null)
            .Select(question => (object)new
            {
                id = CodexSession.ReadText(question, "question"),
                question = CodexSession.ReadText(question, "question"),
                isOther = true,
                options = Property(question, "options")
            }).ToArray();
    }

    private void PublishMessage(string? id, string text)
    {
        receivedText = true;
        Publish("item/completed", new { item = new { id = id ?? Guid.NewGuid().ToString("N"), type = "agentMessage", text } });
    }

    private void Resolve(string id)
    {
        if (approvals.TryRemove(id, out _))
            Publish("serverRequest/resolved", new { requestId = id });
    }

    private void Publish(string method, object data, string? id = null) => Message?.Invoke(id is null
        ? JsonSerializer.SerializeToElement(new { method, @params = data })
        : JsonSerializer.SerializeToElement(new { method, @params = data, id }));

    private static JsonElement Property(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var field) ? field : JsonSerializer.SerializeToElement<object?>(null);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        closed.Cancel();
        if (process is { } running)
        {
            AgentCli.Stop(running);
            running.Dispose();
        }
    }
}
