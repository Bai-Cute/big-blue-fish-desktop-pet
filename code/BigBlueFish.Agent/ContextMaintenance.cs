using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using BigBlueFish.Diagnostics;

namespace BigBlueFish.Agent;

// Metadata belongs to one ACP connection. Only the coordinator's single worker issues requests.
internal sealed class ContextMaintenance(string? endpoint)
{
    private readonly object gate = new();
    private string? observed;
    private bool advertised;
    private int? used;
    private int revision;
    private bool unavailable;
    internal bool FirstTurn = true;

    internal static string Endpoint() => OperatingSystem.IsWindows()
        ? @"\\.\pipe\bbf-" + Guid.NewGuid().ToString("N")
        : Path.Combine(Path.GetTempPath(), "bbf-" + Guid.NewGuid().ToString("N") + ".sock");

    internal void Observe(JsonElement data)
    {
        if (endpoint != null || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("sessionId", out var id) || id.ValueKind != JsonValueKind.String ||
            !data.TryGetProperty("update", out var u) || u.ValueKind != JsonValueKind.Object ||
            !u.TryGetProperty("sessionUpdate", out var category) || category.ValueKind != JsonValueKind.String) return;
        string? name = category.GetString();
        if (name is not ("available_commands_update" or "usage_update")) return;
        lock (gate)
        {
            if (observed != id.GetString()) { observed = id.GetString(); advertised = false; used = null; }
            if (name == "available_commands_update")
                advertised = u.TryGetProperty("availableCommands", out var list) && list.ValueKind == JsonValueKind.Array &&
                    list.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("name", out var n)
                        && n.ValueKind == JsonValueKind.String && n.GetString() == "compact");
            else
            {
                revision++;
                used = Count(u);
            }
        }
    }

    private static int? Count(JsonElement u) => u.TryGetProperty("used", out var n) && n.ValueKind == JsonValueKind.Number
        && n.TryGetInt32(out int count) && count >= 0 ? count : null;

    private async Task<int?> Native(string sessionId, int compact, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(compact == 0 ? 2500 : 115000);
        var ct = deadline.Token;
        using var socket = OperatingSystem.IsWindows() ? null : new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var pipe = OperatingSystem.IsWindows() ? new NamedPipeClientStream(".", endpoint![9..], PipeDirection.InOut, PipeOptions.Asynchronous) : null;
        if (pipe != null) await pipe.ConnectAsync(1200, ct);
        else await socket!.ConnectAsync(new UnixDomainSocketEndPoint(endpoint!), ct);
        using Stream stream = pipe is null ? new NetworkStream(socket!) : pipe;
        await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { sessionId, compact }) + "\n"), ct);
        using var reader = new StreamReader(stream);
        var reply = JsonSerializer.Deserialize<JsonElement>(await reader.ReadLineAsync(ct) ?? throw new EndOfStreamException());
        var state = reply.GetProperty("state").GetString();
        if (state == "unsupported") unavailable = true;
        if (state is "busy" or "unsupported") { Log(state); return null; }
        if (state != (compact == 0 ? "measured" : "completed") && state != "unchanged") throw new IOException();
        return Count(reply);
    }

    private static void Log(string state, int? count = null) =>
        DiagnosticLog.Write(DiagnosticEvent.AgentCompaction, state: state, count: count);

    internal async Task Check(AcpConnection client, string id, int threshold, CompressionGuard guard, CancellationToken token)
    {
        if (unavailable || id.Length == 0 || !client.Alive) return;
        bool requested = false;
        try
        {
            int? before;
            int stamp;
            lock (gate)
            {
                if (endpoint == null && (observed != id || !advertised)) return;
                before = used;
                stamp = revision;
            }
            if (endpoint != null) before = await Native(id, 0, token);
            if (before is not int count || !guard.Begin(id, threshold, count)) return;
            token.ThrowIfCancellationRequested();
            Log("start", count);
            requested = true;
            int? after;
            if (endpoint != null) after = await Native(id, count, token);
            else
            {
                var result = await client.Request("session/prompt", new { sessionId = id,
                    prompt = new[] { new { type = "text", text = "/compact" } } }, token, TimeSpan.FromMinutes(2));
                if (result.GetProperty("stopReason").GetString() != "end_turn") throw new IOException();
                lock (gate) after = observed == id && revision != stamp ? used : null;
            }
            if (after is not int value) { Log("unverified"); return; }
            guard.End(count, value);
            Log(value < count ? "success" : "unchanged", value);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Log("cancelled"); throw; }
        catch (TimeoutException) when (requested && endpoint == null)
        {
            Log("timeout");
            try { await client.Notify("session/cancel", new { sessionId = id }, token).WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            if (!requested) unavailable = true;
            Log(requested ? "failed" : "unsupported");
        }
    }
}

// Survives reconnects. Don't keep paying to summarize the fixed prompt or a history that didn't shrink.
internal sealed class CompressionGuard
{
    private string? session;
    private int limit;
    private long retryAt;
    internal bool Begin(string id, int threshold, int count)
    {
        if (id != session || threshold != limit || count < threshold)
        {
            session = id; limit = threshold; retryAt = threshold;
        }
        if (count < retryAt) return false;
        retryAt = (long)count + Math.Max(4096, threshold / 4);
        return true;
    }
    internal void End(int before, int after)
    {
        if (after < limit) retryAt = limit;
        else if (after < before) retryAt = (long)after + Math.Max(4096, limit / 4);
    }
}
