using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Linkbase.Tests.CircuitLoad;

// A call the server made to the browser's JavaScript, such as drawing the graph.
internal sealed record JsCall(string Identifier, string ArgsJson, long TargetId);

// One Blazor Server circuit with no browser behind it: it speaks the SignalR "blazorpack" protocol to a running app, does what
// blazor.web.js does to keep the circuit alive (acknowledges each render batch, answers each JavaScript call), and sends the
// events a person's typing in the Explore search box would. What the server does for it is the real thing: prerendering,
// the circuit, its components and their database reads. What it doesn't do is draw anything or run the page's scripts.
internal sealed partial class HeadlessCircuit : IAsyncDisposable
{
    private const string Separator = "\u001e";

    private readonly ClientWebSocket _socket = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(Func<JsCall, bool> Match, TaskCompletionSource<JsCall> Source)> _waiters = [];
    private readonly Dictionary<string, TaskCompletionSource<object?[]>> _completions = [];
    private readonly Action<string>? _trace;
    private Task _receiving = Task.CompletedTask;
    private Task _pinging = Task.CompletedTask;
    private long _invocation;
    private long _calls;
    private long _nextJsObject = 1;
    private long _interopObject = -1;
    private ulong _inputHandler;
    private ulong _keyDownHandler;

    private HeadlessCircuit(Action<string>? trace) => _trace = trace;

    // Set when the server reports an error or closes the circuit. Nothing works after that.
    public string? Failure { get; private set; }

    // Whether the Explore page has finished its first render: the search box is wired up and the graph module is loaded.
    public bool Ready => _inputHandler != 0 && _keyDownHandler != 0 && _graphReady;

    public int Batches { get; private set; }

    public int Errors { get; private set; }

    private volatile bool _graphReady;

    public static async Task<HeadlessCircuit> OpenAsync(
        Uri baseUri, HttpClient http, CookieContainer cookies, Action<string>? trace, CancellationToken cancel)
    {
        var page = await http.GetStringAsync(new Uri(baseUri, "explore"), cancel);
        var (components, state) = Markers(page);

        var circuit = new HeadlessCircuit(trace);
        var negotiated = await http.PostAsync(new Uri(baseUri, "_blazor/negotiate?negotiateVersion=1"), null, cancel);
        negotiated.EnsureSuccessStatusCode();
        using var negotiation = JsonDocument.Parse(await negotiated.Content.ReadAsStringAsync(cancel));
        var token = negotiation.RootElement.TryGetProperty("connectionToken", out var t) ? t.GetString() : negotiation.RootElement.GetProperty("connectionId").GetString();

        var socketUri = new UriBuilder(new Uri(baseUri, "_blazor")) { Scheme = baseUri.Scheme == "https" ? "wss" : "ws", Query = $"id={Uri.EscapeDataString(token!)}" }.Uri;
        circuit._socket.Options.Cookies = cookies;
        await circuit._socket.ConnectAsync(socketUri, cancel);
        await circuit._socket.SendAsync(Encoding.UTF8.GetBytes("{\"protocol\":\"blazorpack\",\"version\":1}" + Separator), WebSocketMessageType.Text, true, cancel);

        circuit._receiving = circuit.ReceiveAsync();
        circuit._pinging = circuit.PingAsync();

        // The browser's StartCircuit: where the page is, the components the server prerendered on it, and the state it saved.
        var result = await circuit.InvokeAsync("StartCircuit", [baseUri.ToString(), new Uri(baseUri, "explore").ToString(), components, state], cancel);
        if (result is not string { Length: > 0 })
        {
            throw new InvalidOperationException("The server wouldn't start a circuit.");
        }

        return circuit;
    }

    // The markers Blazor leaves in the prerendered page: the descriptors of its interactive components, in order, and the
    // state they persisted. These are what blazor.web.js passes to StartCircuit.
    private static (string Components, string State) Markers(string page)
    {
        var descriptors = new List<(long Sequence, string Json)>();
        foreach (Match match in ComponentMarker().Matches(page))
        {
            using var json = JsonDocument.Parse(match.Groups[1].Value);
            if (json.RootElement.TryGetProperty("type", out _) && json.RootElement.TryGetProperty("sequence", out var sequence))
            {
                descriptors.Add((sequence.GetInt64(), match.Groups[1].Value));
            }
        }

        if (descriptors.Count == 0)
        {
            throw new InvalidOperationException("The page has no interactive component to start a circuit for. Is the identity set, and the model cookie right?");
        }

        var state = StateMarker().Match(page);
        return ("[" + string.Join(",", descriptors.OrderBy(d => d.Sequence).Select(d => d.Json)) + "]", state.Success ? state.Groups[1].Value : "");
    }

    [GeneratedRegex("<!--Blazor:(\\{.*?\\})-->", RegexOptions.Singleline)]
    private static partial Regex ComponentMarker();

    [GeneratedRegex("<!--Blazor-Server-Component-State:(.*?)-->", RegexOptions.Singleline)]
    private static partial Regex StateMarker();

    // Types into the search box one key at a time, as a person does.
    public async Task TypeAsync(string text, int keyMs, CancellationToken cancel)
    {
        var typed = new StringBuilder();
        foreach (var character in text)
        {
            typed.Append(character);
            await DispatchAsync(_inputHandler, "input", $"{{\"value\":{JsonSerializer.Serialize(typed.ToString())}}}", cancel);
            await Task.Delay(keyMs, cancel);
        }
    }

    public Task PressAsync(string key, CancellationToken cancel) =>
        DispatchAsync(_keyDownHandler, "keydown", $"{{\"type\":\"keydown\",\"key\":{JsonSerializer.Serialize(key)},\"code\":{JsonSerializer.Serialize(key)}}}", cancel);

    // Waits for the next call the server makes that matches, which is how a search is seen to have finished: the page tells
    // the graph to draw what it found.
    public Task<JsCall> NextCallAsync(Func<JsCall, bool> match, TimeSpan timeout)
    {
        var source = new TaskCompletionSource<JsCall>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiters)
        {
            _waiters.Add((match, source));
        }

        return source.Task.WaitAsync(timeout);
    }

    private async Task DispatchAsync(ulong handler, string eventName, string argsJson, CancellationToken cancel)
    {
        if (_interopObject < 0 || handler == 0)
        {
            throw new InvalidOperationException("The page isn't ready for events yet.");
        }

        var descriptor = $"{{\"eventHandlerId\":{handler},\"eventName\":\"{eventName}\",\"eventFieldInfo\":null}}";
        await SendAsync("BeginInvokeDotNetFromJS", [Interlocked.Increment(ref _calls).ToString(System.Globalization.CultureInfo.InvariantCulture), null, "DispatchEventAsync", _interopObject, $"[{descriptor},{argsJson}]"], cancel);
    }

    private async Task<object?> InvokeAsync(string target, object?[] args, CancellationToken cancel)
    {
        var id = Interlocked.Increment(ref _invocation).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var completion = new TaskCompletionSource<object?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_completions)
        {
            _completions[id] = completion;
        }

        await SendMessageAsync(id, target, args, cancel);
        var done = await completion.Task.WaitAsync(TimeSpan.FromSeconds(60), cancel);

        // [3, headers, id, kind, result]: kind 1 is an error, 2 has no result, 3 has one.
        if (done[3] is 1L)
        {
            throw new InvalidOperationException(done[4]?.ToString());
        }

        return done.Length > 4 ? done[4] : null;
    }

    private Task SendAsync(string target, object?[] args, CancellationToken cancel) => SendMessageAsync(null, target, args, cancel);

    private async Task SendMessageAsync(string? invocationId, string target, object?[] args, CancellationToken cancel)
    {
        var writer = new MessagePackWriter();
        writer.ArrayHeader(6);
        writer.Int(1);
        writer.MapHeader(0);
        writer.String(invocationId);
        writer.String(target);
        writer.ArrayHeader(args.Length);
        foreach (var arg in args)
        {
            switch (arg)
            {
                case null:
                    writer.Nil();
                    break;
                case string text:
                    writer.String(text);
                    break;
                case long number:
                    writer.Int(number);
                    break;
                case int number:
                    writer.Int(number);
                    break;
                case bool flag:
                    writer.Bool(flag);
                    break;
                default:
                    throw new ArgumentException($"Can't send a {arg.GetType().Name}.");
            }
        }

        writer.ArrayHeader(0);
        await FrameAndSendAsync(writer.ToArray(), cancel);
    }

    private async Task FrameAndSendAsync(byte[] message, CancellationToken cancel)
    {
        var framed = new List<byte>();
        var length = message.Length;
        do
        {
            var part = length & 0x7f;
            length >>= 7;
            framed.Add((byte)(length > 0 ? part | 0x80 : part));
        }
        while (length > 0);
        framed.AddRange(message);

        await _sending.WaitAsync(cancel);
        try
        {
            await _socket.SendAsync(framed.ToArray(), WebSocketMessageType.Binary, true, cancel);
        }
        finally
        {
            _sending.Release();
        }
    }

    // The browser pings every 15 s. The server drops a circuit it hasn't heard from in 30.
    private async Task PingAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), _stop.Token);
                await FrameAndSendAsync([0x91, 0x06], _stop.Token);
            }
        }
        catch (Exception) when (_stop.IsCancellationRequested || _socket.State != WebSocketState.Open)
        {
            // Closing.
        }
    }

    private async Task ReceiveAsync()
    {
        var pending = new List<byte>();
        var buffer = new byte[64 * 1024];
        var handshaken = false;
        try
        {
            while (!_stop.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                var received = await _socket.ReceiveAsync(buffer, _stop.Token);
                if (received.MessageType == WebSocketMessageType.Close)
                {
                    Failure ??= "The server closed the connection.";
                    return;
                }

                pending.AddRange(buffer.AsSpan(0, received.Count).ToArray());
                if (!handshaken)
                {
                    var end = pending.IndexOf(0x1e);
                    if (end < 0)
                    {
                        continue;
                    }

                    var reply = Encoding.UTF8.GetString([.. pending.Take(end)]);
                    if (reply.Contains("error", StringComparison.OrdinalIgnoreCase))
                    {
                        Failure = $"Handshake refused: {reply}";
                        return;
                    }

                    pending.RemoveRange(0, end + 1);
                    handshaken = true;
                }

                while (TryTake(pending, out var message))
                {
                    try
                    {
                        await HandleAsync(message);
                    }
                    catch (Exception e) when (e is InvalidCastException or InvalidDataException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or JsonException)
                    {
                        // A message this client can't read. Say so rather than going quiet.
                        Failure ??= $"The client couldn't read a message from the server: {e.Message}";
                    }
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
            {
                Failure ??= $"The connection dropped: {e.Message}";
            }
        }
        finally
        {
            lock (_completions)
            {
                foreach (var completion in _completions.Values)
                {
                    completion.TrySetException(new InvalidOperationException(Failure ?? "The circuit closed."));
                }
            }
        }
    }

    private static bool TryTake(List<byte> pending, out byte[] message)
    {
        message = [];
        var length = 0;
        var shift = 0;
        var at = 0;
        while (true)
        {
            if (at >= pending.Count)
            {
                return false;
            }

            var b = pending[at++];
            length |= (b & 0x7f) << shift;
            if (b < 0x80)
            {
                break;
            }

            shift += 7;
        }

        if (pending.Count < at + length)
        {
            return false;
        }

        message = pending.GetRange(at, length).ToArray();
        pending.RemoveRange(0, at + length);
        return true;
    }

    private async Task HandleAsync(byte[] message)
    {
        var parts = (object?[])new MessagePackReader(message).Read()!;
        switch (parts[0])
        {
            case 1L:
                await InvocationAsync((string)parts[3]!, (object?[])parts[4]!);
                break;
            case 3L:
                TaskCompletionSource<object?[]>? completion;
                lock (_completions)
                {
                    _completions.Remove((string)parts[2]!, out completion);
                }

                completion?.TrySetResult(parts);
                break;
            case 7L:
                Failure ??= $"The server closed the circuit: {(parts.Length > 1 ? parts[1] : null)}";
                break;
        }
    }

    // What the server asks the browser to do.
    private async Task InvocationAsync(string target, object?[] args)
    {
        switch (target)
        {
            case "JS.RenderBatch":
                Batches++;
                var batchId = (long)args[0]!;
                Remember(RenderBatchReader.Runs((byte[])args[1]!));
                await SendAsync("OnRenderCompleted", [batchId, null], _stop.Token);
                break;
            case "JS.BeginInvokeJS":
                await CallAsync((long)args[0]!, (string)args[1]!, (string)args[2]!, (long)args[4]!);
                break;
            case "JS.EndInvokeDotNet":
                // (callId, succeeded, result). A failed event is the page throwing, which would drop a real circuit too.
                if (args[1] is false)
                {
                    Errors++;
                    _trace?.Invoke($"An event failed: {args[2]}");
                }

                break;
            case var other when other != "JS.Error":
                _trace?.Invoke($"Server call {other}");
                break;
            case "JS.Error":
                Failure ??= $"The page failed: {args[0]}";
                _trace?.Invoke(Failure);
                break;
        }
    }

    // The search box is the input labelled "Search phrase". Its handlers are found as the page draws, and again whenever
    // they are replaced. A replacement arrives without its element, so it is taken to be the box's when nothing else on
    // the page listens for that event.
    private void Remember(IReadOnlyList<ElementRun> runs)
    {
        foreach (var run in runs)
        {
            var isSearch = run.Attributes.Any(a => a is { Name: "aria-label", Value: "Search phrase" });
            if (isSearch || run.Element is null)
            {
                foreach (var attribute in run.Attributes.Where(a => a.HandlerId != 0))
                {
                    _trace?.Invoke($"  {(isSearch ? "search box" : "orphan")} {attribute.Name} = {attribute.HandlerId}");
                    if (attribute.Name == "oninput")
                    {
                        _inputHandler = attribute.HandlerId;
                    }
                    else if (attribute.Name == "onkeydown")
                    {
                        _keyDownHandler = attribute.HandlerId;
                    }
                }
            }
        }
    }

    private async Task CallAsync(long handle, string identifier, string argsJson, long targetId)
    {
        var call = new JsCall(identifier, argsJson, targetId);
        _trace?.Invoke($"JS {identifier}({(argsJson.Length > 120 ? argsJson[..120] + "..." : argsJson)}) on {targetId}");

        // The renderer announces the object the browser sends events to.
        if (identifier == "Blazor._internal.attachWebRendererInterop")
        {
            using var json = JsonDocument.Parse(argsJson);
            _interopObject = json.RootElement[1].GetProperty("__dotNetObject").GetInt64();
        }

        if (identifier == "create")
        {
            _graphReady = true;
        }

        if (handle != 0)
        {
            // Modules come back as references to objects, a registration returns its handle, everything else is void.
            var result = identifier switch
            {
                "import" => $"{{\"__jsObjectId\":{Interlocked.Increment(ref _nextJsObject)}}}",
                "register" => "1",
                _ => "null",
            };
            await SendAsync("EndInvokeJSFromDotNet", [handle, true, $"[{handle},true,{result}]"], _stop.Token);
        }

        List<(Func<JsCall, bool> Match, TaskCompletionSource<JsCall> Source)> matched;
        lock (_waiters)
        {
            matched = [.. _waiters.Where(w => w.Match(call))];
            _waiters.RemoveAll(w => matched.Contains(w));
        }

        foreach (var (_, source) in matched)
        {
            source.TrySetResult(call);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", timeout.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // Already gone.
        }

        await Task.WhenAll(_receiving, _pinging).WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { }, TaskScheduler.Default);
        _socket.Dispose();
        _stop.Dispose();
        _sending.Dispose();
    }
}
