using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Str.Api.Hubs;
using Str.Api.Security;

namespace Str.Tests;

/// <summary>
/// A quién llega cada aviso del tiempo real. El hub admite a Operación (operadores y pantallas de la línea); el cuerpo de
/// cada evento del Sizer es de la vista Técnico, que por HTTP pide Soporte o Admin.
/// </summary>
public sealed class HubAudienceTests
{
    private static ClaimsPrincipal UserWith(params string[] roles) =>
        new(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test", ClaimTypes.Name, ClaimTypes.Role));

    [Theory]
    [InlineData(Roles.Soporte, true)]
    [InlineData(Roles.Admin, true)]
    [InlineData(Roles.Operador, false)]
    [InlineData(Roles.Supervisor, false)]
    [InlineData("Pantalla:operacion", false)]
    public async Task Only_technical_connections_join_the_technical_group(string role, bool joins)
    {
        var groups = new RecordingGroups();
        var hub = new MonitorHub(new HubSessions()) { Context = new FakeCallerContext(UserWith(role)), Groups = groups };

        await hub.OnConnectedAsync();

        Assert.Equal(joins, groups.Added.Contains(MonitorHub.TechnicalGroup));
    }

    [Fact]
    public async Task Sizer_events_go_to_the_technical_group_and_the_rest_to_everyone()
    {
        var hub = new RecordingHubContext();
        var notifier = new SignalRNotifier(hub);
        notifier.Queue("sizerEvent", new { Id = 1 });
        notifier.Queue("changed", new { kind = "pack" });

        await notifier.FlushAsync(CancellationToken.None);

        Assert.Equal(new[] { ("group:technical", "sizerEvent"), ("all", "changed") }, hub.Sent);
    }

    private sealed class FakeCallerContext(ClaimsPrincipal user) : HubCallerContext
    {
        public override string ConnectionId => "c1";
        public override string? UserIdentifier => "1";
        public override ClaimsPrincipal? User => user;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class RecordingGroups : IGroupManager
    {
        public List<string> Added { get; } = [];

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add(groupName);
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingHubContext : IHubContext<MonitorHub>
    {
        public List<(string Audience, string Method)> Sent { get; } = [];

        public IHubClients Clients => new RecordingClients(Sent);
        public IGroupManager Groups { get; } = new RecordingGroups();
    }

    private sealed class RecordingClients(List<(string Audience, string Method)> sent) : IHubClients
    {
        private IClientProxy To(string audience) => new Proxy(sent, audience);

        public IClientProxy All => To("all");
        public IClientProxy Group(string groupName) => To("group:" + groupName);
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => To("all-except");
        public IClientProxy Client(string connectionId) => To("client");
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => To("clients");
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => To("group-except");
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => To("groups");
        public IClientProxy User(string userId) => To("user");
        public IClientProxy Users(IReadOnlyList<string> userIds) => To("users");

        private sealed class Proxy(List<(string Audience, string Method)> sent, string audience) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                sent.Add((audience, method));
                return Task.CompletedTask;
            }
        }
    }
}
