using Microsoft.Extensions.Logging;
using Str.Application.Abstractions;
using Str.Application.Traceability;

namespace Str.Integrations.Erp;

/// <summary>Adaptador de desarrollo: solo escribe en el log. Los de SAP/Oracle implementan la misma interfaz.</summary>
public sealed class LoggingErpPublisher(ILogger<LoggingErpPublisher> log) : IErpPublisher
{
    public string Destination => ErpMessages.LogDestination;

    public Task PublishAsync(OutboxItem item, CancellationToken ct)
    {
        log.LogInformation("ERP(log) {Type} clave={Key} payload={Payload}", item.MessageType, item.IdempotencyKey, item.Payload);
        return Task.CompletedTask;
    }
}
