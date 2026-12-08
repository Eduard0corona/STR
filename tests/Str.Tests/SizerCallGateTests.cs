using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Str.Application.Abstractions;
using Str.Integrations.Sizer;

namespace Str.Tests;

/// <summary>
/// La API del Sizer atiende una petición a la vez y pide no bajar de 5 s entre llamadas. El reloj es falso: el tiempo
/// solo avanza cuando la prueba lo dice.
/// </summary>
public class SizerCallGateTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly TimeSpan Five = TimeSpan.FromSeconds(5);

    private readonly FakeTimeProvider _time = new();

    private SizerCallGate Gate() => new(Five, _time);

    /// <summary>Si la tarea termina en un tiempo real razonable. Para comprobar que algo NO pasó se usa un plazo corto.</summary>
    private static async Task<bool> Within(Task task, int ms = 2000) => await Task.WhenAny(task, Task.Delay(ms)) == task;

    private static Func<CancellationToken, Task<int>> Marking(TaskCompletionSource started) => _ =>
    {
        started.TrySetResult();
        return Task.FromResult(0);
    };

    [Fact]
    public async Task The_first_call_goes_out_at_once()
    {
        Assert.Equal(7, await Gate().RunAsync(_ => Task.FromResult(7), Ct));
    }

    [Fact]
    public async Task The_next_call_waits_until_five_seconds_after_the_previous_one_ended()
    {
        var gate = Gate();
        await gate.RunAsync(_ => Task.FromResult(0), Ct);
        var started = new TaskCompletionSource();

        var second = gate.RunAsync(Marking(started), Ct);
        _time.Advance(TimeSpan.FromSeconds(4.9));
        Assert.False(await Within(started.Task, 200));
        _time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(await Within(started.Task));
        await second;
    }

    [Fact]
    public async Task The_pause_counts_from_the_end_of_a_slow_call()
    {
        var gate = Gate();
        var answer = new TaskCompletionSource<int>();
        var first = gate.RunAsync(_ => answer.Task, Ct);
        _time.Advance(TimeSpan.FromSeconds(3));
        answer.SetResult(0);
        await first;
        var started = new TaskCompletionSource();

        var second = gate.RunAsync(Marking(started), Ct);
        _time.Advance(TimeSpan.FromSeconds(4.9));
        Assert.False(await Within(started.Task, 200));
        _time.Advance(TimeSpan.FromSeconds(0.1));
        Assert.True(await Within(started.Task));
        await second;
    }

    [Fact]
    public async Task Two_calls_never_go_out_at_the_same_time()
    {
        var gate = Gate();
        var answer = new TaskCompletionSource<int>();
        var first = gate.RunAsync(_ => answer.Task, Ct);
        var started = new TaskCompletionSource();

        var second = gate.RunAsync(Marking(started), Ct);
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(await Within(started.Task, 200));

        answer.SetResult(0);
        await first;
        Assert.False(await Within(started.Task, 200));
        _time.Advance(Five);
        Assert.True(await Within(started.Task));
        await second;
    }

    [Fact]
    public async Task A_failed_call_also_counts()
    {
        var gate = Gate();
        await Assert.ThrowsAsync<HttpRequestException>(
            () => gate.RunAsync(_ => Task.FromException<int>(new HttpRequestException("sin respuesta")), Ct));
        var started = new TaskCompletionSource();

        var second = gate.RunAsync(Marking(started), Ct);
        Assert.False(await Within(started.Task, 200));
        _time.Advance(Five);
        Assert.True(await Within(started.Task));
        await second;
    }

    [Fact]
    public async Task A_call_cancelled_while_waiting_never_reaches_the_sizer_nor_blocks_the_next()
    {
        var gate = Gate();
        await gate.RunAsync(_ => Task.FromResult(0), Ct);
        using var cancel = new CancellationTokenSource();
        var reached = false;

        var waiting = gate.RunAsync(_ => { reached = true; return Task.FromResult(0); }, cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.False(reached);

        var started = new TaskCompletionSource();
        var next = gate.RunAsync(Marking(started), Ct);
        _time.Advance(Five);
        Assert.True(await Within(started.Task));
        await next;
    }

    [Fact]
    public void The_configuration_can_lengthen_the_pause_but_not_shorten_it()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => SizerCallGate.FromOptions(new SizerOptions { MinSecondsBetweenCalls = 2 }, _time));

        var gate = SizerCallGate.FromOptions(new SizerOptions { MinSecondsBetweenCalls = 8 }, _time);

        Assert.Equal(TimeSpan.FromSeconds(8), gate.MinInterval);
    }

    [Fact]
    public async Task Every_call_to_the_sizer_goes_through_the_shared_gate()
    {
        var gate = Gate();
        var sizer = new RecordingSizer(_time);
        using var http = new HttpClient(sizer) { BaseAddress = new Uri("http://sizer:8001/") };
        var events = new SizerHttpEventGateway(http, gate);
        var service = new SizerHttpGateway(http, gate);

        // Un camino de código por llamada: POST y GET de SizerEventService, GET y ChangeBatch de SizerService.
        Assert.True(await events.SubscribeAsync("PackComplete", "http://str:5080/integrations/sizer/events", Ct));
        Assert.Equal(5L, await AfterThePause(events.GetLastEventIdAsync("PackComplete", Ct)));
        Assert.Equal("[]", await AfterThePause(service.GetOutletsJsonAsync(Ct)));
        Assert.Equal(2694, await AfterThePause(service.ChangeBatchAsync("L-PRUEBA", Ct)));

        Assert.Equal(new[]
        {
            "/SizerEventService/api/Subscribe",
            "/SizerEventService/api/GetLastEventId",
            "/SizerService/api/GetOutlets",
            "/SizerService/api/ChangeBatch",
        }, sizer.Paths);
        Assert.All(sizer.Times.Zip(sizer.Times.Skip(1)), t => Assert.Equal(Five, t.Second - t.First));
    }

    [Fact]
    public async Task The_api_registration_gives_both_clients_the_same_gate()
    {
        // El mismo registro que usa Program.cs; solo se cambia la red por el Sizer falso.
        var sizer = new RecordingSizer(_time);
        var services = new ServiceCollection();
        services.AddSizerClients(new SizerOptions(), new Uri("http://sizer:8001/"), _time);
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => sizer));
        await using var provider = services.BuildServiceProvider();
        var events = provider.GetRequiredService<ISizerEventGateway>();
        var service = provider.GetRequiredService<ISizerGateway>();

        Assert.True(await events.SubscribeAsync("PackComplete", "http://str:5080/integrations/sizer/events", Ct));
        Assert.Equal("[]", await AfterThePause(service.GetOutletsJsonAsync(Ct)));

        Assert.Equal(Five, sizer.Times[1] - sizer.Times[0]);
    }

    [Fact]
    public async Task The_gate_records_how_each_call_ended_for_the_dashboard()
    {
        var status = new SizerConnectionStatus(_time);
        var gate = new SizerCallGate(Five, _time, status);

        await gate.RunAsync("Subscribe", _ => Task.FromResult(1), Ct);
        Assert.Equal(("Subscribe", true), (status.Snapshot().LastCall!.Operation, status.Snapshot().LastCall!.Ok));
        Assert.Null(status.Snapshot().LastFailure);

        await Assert.ThrowsAsync<HttpRequestException>(() => AfterThePause(
            gate.RunAsync<int>("GetOutlets", _ => throw new HttpRequestException("sin respuesta"), Ct)));
        var failed = status.Snapshot().LastCall!;
        Assert.Equal(("GetOutlets", false, "sin respuesta"), (failed.Operation, failed.Ok, failed.Error));
        Assert.Equal(failed, status.Snapshot().LastFailure);

        await AfterThePause(gate.RunAsync("GetEvents", _ => Task.FromResult(2), Ct));
        Assert.True(status.Snapshot().LastCall!.Ok);
        Assert.Equal("GetOutlets", status.Snapshot().LastFailure!.Operation);
    }

    [Fact]
    public async Task A_call_cut_short_because_str_is_stopping_is_not_a_sizer_failure()
    {
        var status = new SizerConnectionStatus(_time);
        var gate = new SizerCallGate(Five, _time, status);
        using var stopping = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.RunAsync<int>("UnSubscribe", async c =>
        {
            await stopping.CancelAsync();
            c.ThrowIfCancellationRequested();
            return 0;
        }, stopping.Token));

        Assert.Null(status.Snapshot().LastCall);
    }

    [Fact]
    public async Task An_http_timeout_against_the_sizer_is_a_failure_even_though_it_looks_like_a_cancellation()
    {
        // HttpClient informa su timeout con TaskCanceledException aunque nadie haya cancelado: es la falla más
        // probable en planta, porque el Sizer atiende una petición a la vez.
        var status = new SizerConnectionStatus(_time);
        var gate = new SizerCallGate(Five, _time, status);

        await Assert.ThrowsAsync<TaskCanceledException>(() => gate.RunAsync<int>("GetOutlets",
            _ => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 15 seconds elapsing."),
            Ct));

        var failed = status.Snapshot().LastCall!;
        Assert.False(failed.Ok);
        Assert.Equal("GetOutlets", status.Snapshot().LastFailure!.Operation);
    }

    [Fact]
    public async Task A_200_that_does_not_bring_the_expected_answer_is_a_failed_call()
    {
        // El Sizer responde 200 a ChangeBatch, pero sin el id del lote: la llamada no salió bien.
        var status = new SizerConnectionStatus(_time);
        var gate = new SizerCallGate(Five, _time, status);
        var sizer = new RecordingSizer(_time) { ChangeBatchBody = "false" };
        using var http = new HttpClient(sizer) { BaseAddress = new Uri("http://sizer:8001/") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => new SizerHttpGateway(http, gate).ChangeBatchAsync("L-PRUEBA", Ct));

        var failed = status.Snapshot().LastCall!;
        Assert.Equal(("ChangeBatch", false), (failed.Operation, failed.Ok));
        Assert.Contains("Respuesta inesperada", failed.Error);
    }

    [Fact]
    public async Task The_gateways_name_each_call_after_the_sizer_method()
    {
        var status = new SizerConnectionStatus(_time);
        var gate = new SizerCallGate(Five, _time, status);
        using var http = new HttpClient(new RecordingSizer(_time)) { BaseAddress = new Uri("http://sizer:8001/") };

        await new SizerHttpEventGateway(http, gate).GetLastEventIdAsync("PackComplete", Ct);
        Assert.Equal("GetLastEventId", status.Snapshot().LastCall!.Operation);

        await AfterThePause(new SizerHttpGateway(http, gate).ChangeBatchAsync("L-PRUEBA", Ct));
        Assert.Equal("ChangeBatch", status.Snapshot().LastCall!.Operation);
    }

    /// <summary>La llamada no sale hasta que pasan 5 s del reloj falso.</summary>
    private async Task<T> AfterThePause<T>(Task<T> call)
    {
        Assert.False(await Within(call, 200));
        _time.Advance(Five);
        Assert.True(await Within(call));
        return await call;
    }

    /// <summary>Sizer falso: anota qué se pidió y a qué hora del reloj falso.</summary>
    private sealed class RecordingSizer(TimeProvider time) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public List<DateTimeOffset> Times { get; } = [];
        public string ChangeBatchBody { get; set; } = "2694";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            Times.Add(time.GetUtcNow());
            var body = request.RequestUri.AbsolutePath.Split('/')[^1] switch
            {
                "Subscribe" => "true",
                "GetLastEventId" => "5",
                "ChangeBatch" => ChangeBatchBody,
                _ => "[]",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }
}
