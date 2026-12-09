using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Linkbase.Tests.CircuitLoad;
using Xunit.Abstractions;

namespace Linkbase.Tests;

// Skipped unless LINKBASE_CIRCUIT_URL names a running app. See "Many circuits at once" in docs/performance.md.
public sealed class CircuitLoadFactAttribute : FactAttribute
{
    public CircuitLoadFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(CircuitLoadTests.AppUrl))
        {
            Skip = "Set LINKBASE_CIRCUIT_URL, or run scripts/circuit-load-test.ps1. See docs/performance.md.";
        }
    }
}

// Many people using the Explore search at once, through real Blazor Server circuits to a running app. Each simulated person
// signs in, opens Explore on a model, waits for the page, then every interval types a word into the search box and presses
// Enter, as a person would. The app, its prerendering, its circuits and its database reads are the real thing, so this
// measures what LoadTests cannot: the memory and CPU a circuit costs, and how searching feels with hundreds of them open.
// The client draws nothing, so the browser's own cost isn't in the numbers. It reads only.
[Trait("Category", "Performance")]
public sealed partial class CircuitLoadTests(ITestOutputHelper output)
{
    public static readonly string? AppUrl = Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_URL");

    // Words that appear in the names of the Archimate example. LINKBASE_CIRCUIT_TERMS replaces them for another model.
    private static readonly string[] DefaultTerms =
    [
        "customer", "supplier", "delivery", "payment", "loyalty", "order", "identity", "notification", "shelf", "tax", "queue",
        "vendor", "stores", "online", "wholesale", "logistics", "batch", "label", "capture", "insight",
    ];

    private sealed record Search(int User, double Ms, bool Ok, bool Empty, int Presses);

    private sealed record Connection(int User, double Ms, bool Ok);

    private sealed record Usage(double ElapsedSeconds, string Container, double CpuPercent, double MemoryMb);

    private static int Setting(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var value) && value > 0 ? value : fallback;

    private static double Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

    private static string Ms(double value) => value >= 10_000 ? $"{value / 1000:0.0} s" : string.Create(CultureInfo.InvariantCulture, $"{value:0} ms");

    // Signs in as a made-up person on the demo identity, the way the sign-in page does, then picks the model.
    private static async Task<(HttpClient Http, CookieContainer Cookies)> SignInAsync(Uri baseUri, string user, string model)
    {
        var cookies = new CookieContainer();
        var http = new HttpClient(new SocketsHttpHandler { CookieContainer = cookies, UseCookies = true, MaxConnectionsPerServer = 2000, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(120),
        };

        if (Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_COOKIE") is { Length: > 0 } cookie)
        {
            cookies.SetCookies(baseUri, cookie.Replace("; ", ",", StringComparison.Ordinal));
        }
        else
        {
            var page = await http.GetStringAsync(new Uri(baseUri, "signin"));
            var token = Token().Match(page);
            if (!token.Success)
            {
                throw new InvalidOperationException("The sign-in page has no token. Is the app on the demo identity (Security:Identity=demo)?");
            }

            var response = await http.PostAsync(new Uri(baseUri, "signin/as"), new FormUrlEncodedContent([new("user", user), new("__RequestVerificationToken", token.Groups[1].Value)]));
            if (response.Headers.Location?.OriginalString.Contains("error", StringComparison.Ordinal) != false)
            {
                throw new InvalidOperationException($"The demo sign-in refused '{user}'. Set LINKBASE_CIRCUIT_USER to a person the sign-in page lists.");
            }
        }

        cookies.Add(baseUri, new Cookie("linkbase-model", model, "/"));
        return (http, cookies);
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    // CPU and memory of the named containers, from docker stats, so the cost of the circuits shows beside the latency.
    private static async Task<List<(string Name, double Cpu, double MemoryMb)>> DockerStatsAsync(string[] containers)
    {
        if (containers.Length == 0)
        {
            return [];
        }

        var start = new ProcessStartInfo("docker", ["stats", "--no-stream", "--format", "{{.Name}}|{{.CPUPerc}}|{{.MemUsage}}", .. containers])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using var process = Process.Start(start)!;
            var text = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            var found = new List<(string, double, double)>();
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split('|');
                if (parts.Length == 3)
                {
                    var used = parts[2].Split('/')[0].Trim();
                    var number = double.Parse(Regex.Match(used, @"[\d.]+").Value, CultureInfo.InvariantCulture);
                    var mb = used.EndsWith("GiB", StringComparison.Ordinal) ? number * 1024 : used.EndsWith("KiB", StringComparison.Ordinal) ? number / 1024 : number;
                    found.Add((parts[0], double.Parse(parts[1].TrimEnd('%'), CultureInfo.InvariantCulture), mb));
                }
            }

            return found;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FormatException or InvalidOperationException)
        {
            return [];
        }
    }

    [CircuitLoadFact]
    public async Task Many_people_can_search_at_once_through_real_circuits()
    {
        var baseUri = new Uri(AppUrl!.TrimEnd('/') + "/");
        var levels = (Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_USERS") ?? "10")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList();
        var steady = TimeSpan.FromSeconds(Setting("LINKBASE_CIRCUIT_SECONDS", 60));
        var ramp = TimeSpan.FromSeconds(Setting("LINKBASE_CIRCUIT_RAMP_SECONDS", 20));
        var interval = TimeSpan.FromMilliseconds(Setting("LINKBASE_CIRCUIT_INTERVAL_MS", 10_000));
        var model = Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_MODEL") is { Length: > 0 } m ? m : "archimate";
        var person = Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_USER") is { Length: > 0 } u ? u : "guest";
        var terms = Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_TERMS") is { Length: > 0 } t
            ? t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : DefaultTerms;
        var containers = (Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_CONTAINERS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var trace = Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_TRACE") is { Length: > 0 } ? (Action<string>)output.WriteLine : null;

        var report = new StringBuilder();
        report.AppendLine(CultureInfo.InvariantCulture, $"{AppUrl}, model {model}, signed in as {person}. Each person searches once every {interval.TotalSeconds:0.#} s for {steady.TotalSeconds:0} s after a {ramp.TotalSeconds:0} s ramp. Reads only.");
        report.AppendLine().AppendLine("| Circuits | Reached ready | Lost | Searches | Failed | Empty | Second Enter | Search median | 95th | 99th | Slowest | Open page median | 95th |");
        report.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        var failures = new List<string>();
        var usageReport = new StringBuilder();

        foreach (var users in levels)
        {
            var (http, cookies) = await SignInAsync(baseUri, person, model);
            using var _ = http;
            var searches = new ConcurrentBag<Search>();
            var connections = new ConcurrentBag<Connection>();
            var lost = new ConcurrentBag<string>();
            var usage = new ConcurrentBag<Usage>();
            var clock = Stopwatch.StartNew();
            var stopAt = ramp + steady;
            using var stop = new CancellationTokenSource();

            var baseline = await DockerStatsAsync(containers);
            foreach (var (name, cpu, mb) in baseline)
            {
                usage.Add(new Usage(0, name, cpu, mb));
            }

            async Task Sampler()
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        foreach (var (name, cpu, mb) in await DockerStatsAsync(containers))
                        {
                            usage.Add(new Usage(clock.Elapsed.TotalSeconds, name, cpu, mb));
                        }

                        await Task.Delay(3000, stop.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    // The level is over.
                }
            }

            async Task Person(int index)
            {
                var random = new Random((users * 1000) + index);
                await Task.Delay(TimeSpan.FromMilliseconds(ramp.TotalMilliseconds * index / users));
                var opened = Stopwatch.StartNew();
                HeadlessCircuit? circuit = null;
                try
                {
                    using var openTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    circuit = await HeadlessCircuit.OpenAsync(baseUri, http, cookies, trace, openTimeout.Token);
                    while (!circuit.Ready && circuit.Failure is null && opened.Elapsed < TimeSpan.FromSeconds(120))
                    {
                        await Task.Delay(50, openTimeout.Token);
                    }

                    if (!circuit.Ready)
                    {
                        throw new InvalidOperationException(circuit.Failure ?? "The page never finished its first render.");
                    }

                    connections.Add(new Connection(index, opened.Elapsed.TotalMilliseconds, true));
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    connections.Add(new Connection(index, opened.Elapsed.TotalMilliseconds, false));
                    lost.Add($"person {index} never got a page: {e.GetBaseException().Message}");
                    if (circuit is not null)
                    {
                        await circuit.DisposeAsync();
                    }

                    return;
                }

                await using (circuit)
                {
                    // Everyone searches at the same rhythm but not the same moment.
                    await Task.Delay(TimeSpan.FromMilliseconds(random.NextDouble() * interval.TotalMilliseconds));
                    while (clock.Elapsed < stopAt && circuit.Failure is null)
                    {
                        var turn = Stopwatch.StartNew();
                        try
                        {
                            searches.Add(await SearchOnceAsync(circuit, index, terms[random.Next(terms.Length)]));
                        }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        {
                            lost.Add($"person {index} lost the circuit: {circuit.Failure ?? e.GetBaseException().Message}");
                            return;
                        }

                        var rest = interval - turn.Elapsed;
                        if (rest > TimeSpan.Zero)
                        {
                            await Task.Delay(rest);
                        }
                    }

                    if (circuit.Failure is not null)
                    {
                        lost.Add($"person {index} lost the circuit: {circuit.Failure}");
                    }

                    // Everyone stays connected until the level ends, so the last searches see a full house.
                    while (clock.Elapsed < stopAt + TimeSpan.FromSeconds(1) && circuit.Failure is null)
                    {
                        await Task.Delay(500);
                    }
                }
            }

            var sampling = Sampler();
            await Task.WhenAll(Enumerable.Range(0, users).Select(Person));
            await stop.CancelAsync();
            await sampling;

            var good = searches.Where(s => s.Ok).Select(s => s.Ms).Order().ToList();
            var open = connections.Where(c => c.Ok).Select(c => c.Ms).Order().ToList();
            var failed = searches.Count(s => !s.Ok);
            report.AppendLine(CultureInfo.InvariantCulture,
                $"| {users} | {open.Count} | {lost.Count} | {searches.Count} | {failed} | {searches.Count(s => s.Empty)} | {searches.Count(s => s.Presses > 1)} | {Ms(Percentile(good, .5))} | {Ms(Percentile(good, .95))} | {Ms(Percentile(good, .99))} | {Ms(good.LastOrDefault())} | {Ms(Percentile(open, .5))} | {Ms(Percentile(open, .95))} |");

            if (!usage.IsEmpty)
            {
                usageReport.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"With {users} circuits:").AppendLine().AppendLine("| Container | Before | Peak memory | Per circuit | Peak CPU |").AppendLine("| --- | --- | --- | --- | --- |");
                foreach (var group in usage.GroupBy(x => x.Container).OrderBy(g => g.Key))
                {
                    var before = group.Where(x => x.ElapsedSeconds == 0).Select(x => x.MemoryMb).DefaultIfEmpty(0).First();
                    var peak = group.Max(x => x.MemoryMb);
                    usageReport.AppendLine(CultureInfo.InvariantCulture, $"| {group.Key} | {before:0} MB | {peak:0} MB | {(peak - before) / users:0.0} MB | {group.Max(x => x.CpuPercent):0}% |");
                }
            }

            foreach (var group in lost.GroupBy(l => Regex.Replace(l, @"^person \d+ ", "")).OrderByDescending(g => g.Count()).Take(5))
            {
                failures.Add($"{users} circuits: {group.Count()} x {group.Key}");
            }

            if (failed > 0)
            {
                failures.Add($"{users} circuits: {failed} searches failed or timed out.");
            }
        }

        report.Append(usageReport);
        var text = report.ToString();
        output.WriteLine(text);
        if (Environment.GetEnvironmentVariable("LINKBASE_CIRCUIT_REPORT") is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, text);
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // One search the way a person does it: type a word, give the suggestions a moment, press Enter. The first suggestion is
    // sometimes a type or a property, which Enter only adds to the search, so a second Enter runs it. The page answers a
    // finished search by telling the graph to draw, and that is what is timed. Then the search is cleared for the next one.
    private static async Task<Search> SearchOnceAsync(HeadlessCircuit circuit, int user, string term)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await circuit.TypeAsync(term, 120, cancel.Token);
        await Task.Delay(400, cancel.Token);

        var watch = Stopwatch.StartNew();
        var presses = 0;
        JsCall? drawn = null;
        while (drawn is null && presses < 3 && watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            var wait = circuit.NextCallAsync(c => c.Identifier is "update" or "restore", TimeSpan.FromSeconds(presses == 0 ? 4 : 30));
            await circuit.PressAsync("Enter", cancel.Token);
            presses++;
            try
            {
                drawn = await wait;
            }
            catch (TimeoutException)
            {
                // Nothing was drawn, so Enter only added to the search. Press it again.
            }
        }

        var ms = watch.Elapsed.TotalMilliseconds;
        var empty = false;
        if (drawn is not null)
        {
            using var args = JsonDocument.Parse(drawn.ArgsJson);
            empty = args.RootElement[0].GetArrayLength() == 0;
        }

        for (var i = 0; i < 3; i++)
        {
            await circuit.PressAsync("Backspace", cancel.Token);
            await Task.Delay(50, cancel.Token);
        }

        return new Search(user, ms, drawn is not null, empty, presses);
    }
}
