using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>Las personas van a HTTPS antes de escribir su contraseña; el PLC y el Sizer siguen por HTTP.</summary>
public sealed class HttpsForPeopleTests
{
    private static HttpRequest Request(string method, string path, bool https = false, string query = "")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Scheme = https ? "https" : "http";
        context.Request.Host = new HostString("192.168.1.20", 5080);
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        return context.Request;
    }

    [Fact]
    public void The_dashboard_over_http_goes_to_https()
    {
        Assert.Equal("https://192.168.1.20/", HttpsForPeople.Decide(Request("GET", "/"), 443));
        Assert.Equal("https://192.168.1.20:8443/api/trace/lot?code=L1",
            HttpsForPeople.Decide(Request("GET", "/api/trace/lot", query: "?code=L1"), 8443));
    }

    [Fact]
    public void A_password_over_http_is_refused_not_redirected()
    {
        Assert.Equal("", HttpsForPeople.Decide(Request("POST", "/auth/login"), 443));
    }

    [Theory]
    [InlineData("POST", "/integrations/plc/v1/reception/reads")]
    [InlineData("POST", "/integrations/sizer/events")]
    [InlineData("GET", "/health")]
    [InlineData("GET", "/health/ready")]
    public void Equipment_and_health_stay_on_http(string method, string path)
    {
        Assert.Null(HttpsForPeople.Decide(Request(method, path), 443));
    }

    [Fact]
    public void Nothing_changes_over_https_or_without_an_https_endpoint()
    {
        Assert.Null(HttpsForPeople.Decide(Request("GET", "/", https: true), 443));
        Assert.Null(HttpsForPeople.Decide(Request("GET", "/"), null));
    }

    [Theory]
    [InlineData("https://0.0.0.0:443", 443)]
    [InlineData("https://*:8443", 8443)]
    [InlineData("http://0.0.0.0:5080", null)]
    [InlineData(null, null)]
    public void The_https_port_comes_from_kestrel(string? url, int? port)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [HttpsForPeople.HttpsUrlKey] = url }).Build();
        Assert.Equal(port, HttpsForPeople.PortFrom(config));
    }
}
