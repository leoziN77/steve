using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Steve;

internal sealed class CodexSession : IAgentSession
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> calls = new();
    private readonly SemaphoreSlim writeLock = new(1);
    private readonly CancellationTokenSource closed = new();
    private Process? process;
    private int serial;
    private int disposed;
    private string? thread;

    public event Action<JsonElement>? Message;
    public event Action? Ended;
    public string? ThreadId => thread;

    public async Task ConnectAsync(string directory)
    {
        var info = AgentCli.StartInfo(AgentProvider.Codex, directory, "app-server", "--listen", "stdio://");
        process = Process.Start(info) ?? throw new InvalidOperationException("O Codex não abriu.");
        var started = process;
        started.ErrorDataReceived += (_, _) => { };
        started.BeginErrorReadLine();
        _ = Task.Run(() => ReadAsync(started));

        await CallAsync("initialize", new
        {
            clientInfo = new { name = "steve", title = "Steve", version = "1.0.0" },
            capabilities = new { experimentalApi = true }
        });
        await WriteAsync(new { method = "initialized" });
        var response = await CallAsync("thread/start", new
        {
            cwd = directory, approvalPolicy = "on-request", sandbox = "workspace-write", ephemeral = true
        });
        thread = ReadText(response.GetProperty("thread"), "id") ?? throw new InvalidOperationException("O Codex não devolveu a sessão.");
    }

    public async Task SendAsync(string text)
    {
        if (thread is null)
            throw new InvalidOperationException("Conecte o Codex antes de enviar.");
        await CallAsync("turn/start", new { threadId = thread, input = new[] { new { type = "text", text } } });
    }

    public Task RespondAsync(JsonElement id, object result) => WriteAsync(new { id, result });
    public Task UnsupportedAsync(JsonElement id) => WriteAsync(new { id, error = new { code = -32601, message = "Solicitação não suportada pela Steve." } });

    private async Task<JsonElement> CallAsync(string method, object parameters)
    {
        var id = Interlocked.Increment(ref serial);
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        calls[id] = reply;
        try
        {
            await WriteAsync(new { id, method, @params = parameters }).ConfigureAwait(false);
            return await reply.Task.WaitAsync(TimeSpan.FromSeconds(30), closed.Token).ConfigureAwait(false);
        }
        finally { calls.TryRemove(id, out _); }
    }

    private async Task WriteAsync(object item)
    {
        var output = process?.StandardInput ?? throw new IOException("A conexão com o Codex está fechada.");
        var json = JsonSerializer.Serialize(item);
        await writeLock.WaitAsync(closed.Token).ConfigureAwait(false);
        try
        {
            await output.WriteLineAsync(json.AsMemory(), closed.Token).ConfigureAwait(false);
            await output.FlushAsync(closed.Token).ConfigureAwait(false);
        }
        finally { writeLock.Release(); }
    }

    private async Task ReadAsync(Process started)
    {
        try
        {
            while (await started.StandardOutput.ReadLineAsync(closed.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                using var doc = JsonDocument.Parse(line);
                var item = doc.RootElement;
                if (!item.TryGetProperty("method", out _) && item.TryGetProperty("id", out var id)
                    && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var number) && calls.TryGetValue(number, out var call))
                {
                    if (item.TryGetProperty("result", out var result))
                        call.TrySetResult(result.Clone());
                    else
                    {
                        var error = item.TryGetProperty("error", out var details) ? ReadText(details, "message") : null;
                        call.TrySetException(new InvalidOperationException(error ?? "O Codex recusou a operação."));
                    }
                }
                else if (item.TryGetProperty("method", out _))
                    Message?.Invoke(item.Clone());
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        finally
        {
            closed.Cancel();
            Ended?.Invoke();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;
        closed.Cancel();
        if (process is null)
            return;
        AgentCli.Stop(process);
        process.Dispose();
    }

    internal static string? ReadText(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;

}
