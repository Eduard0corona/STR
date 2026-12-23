using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Str.Api;

namespace Str.Tests;

/// <summary>
/// El tope de las integraciones con Kestrel de verdad: un cuerpo sin Content-Length (por partes) solo lo corta Kestrel
/// con IHttpMaxRequestBodySizeFeature, que TestServer no tiene.
/// </summary>
public sealed class IntegrationLimitsTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        IntegrationLimits.Use(_app);
        // Como ReadBodyAsync de los endpoints de integración: lee todo el cuerpo.
        _app.MapPost("/integrations/prueba", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            return Results.Ok((await reader.ReadToEndAsync()).Length);
        });
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private static HttpContent Chunked(int bytes)
    {
        var content = new StreamContent(new MemoryStream(new byte[bytes]));
        content.Headers.ContentLength = null;
        return content;
    }

    [Fact]
    public async Task A_chunked_body_over_64_KB_is_413()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/integrations/prueba") { Content = Chunked((int)IntegrationLimits.MaxBodyBytes + 1) };
        request.Headers.TransferEncodingChunked = true;

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task A_chunked_body_within_the_limit_passes()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/integrations/prueba") { Content = Chunked(1024) };
        request.Headers.TransferEncodingChunked = true;

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>Qué contesta el contrato v1 del PLC cuando Kestrel corta un cuerpo: solo el tope es definitivo.</summary>
public sealed class PlcReplyTests
{
    private static async Task<int?> StatusOf(int kestrelStatus)
    {
        var result = await Endpoints.PlcReplyAsync(
            () => throw new BadHttpRequestException("cortado", kestrelStatus),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None);
        return ((Microsoft.AspNetCore.Http.IStatusCodeHttpResult)result).StatusCode;
    }

    [Fact]
    public async Task A_body_over_the_limit_is_413_so_the_plc_does_not_resend_it() =>
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, await StatusOf(StatusCodes.Status413PayloadTooLarge));

    [Fact]
    public async Task A_body_that_arrived_too_slowly_is_503_so_the_plc_resends_it() =>
        // 408 es de la red: el PLC lo guarda en su CSV y lo reenvía con el mismo requestId.
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, await StatusOf(StatusCodes.Status408RequestTimeout));
}
