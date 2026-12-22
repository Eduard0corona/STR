using System.Globalization;
using System.Text;
using Str.Domain.Traceability;
using Str.Infrastructure.Queries;
using Str.Integrations.Sizer;

namespace Str.Api.Status;

/// <summary>
/// El texto que se copia desde la vista Técnico para mandarlo a soporte: lo mismo que esa vista, más lo que STR
/// registró del Sizer, hasta dónde va la recuperación y los eventos que no se pudieron procesar. Sin secretos: la
/// configuración sale de <see cref="StatusConfig"/>. No llama al Sizer.
/// </summary>
public sealed class DiagnosticReport(
    SystemStatus status,
    StatusQueries queries,
    TraceabilityQueries traceability,
    SizerConnectionStatus sizer,
    ILogger<DiagnosticReport> log)
{
    /// <summary>Cuántos eventos sin procesar se incluyen: los más recientes.</summary>
    public const int FailedLimit = 10;

    /// <summary>Un error de más de esto se corta: el texto tiene que caber en un mensaje.</summary>
    public const int ErrorLength = 300;

    private const string WithoutDatabase = "No se pudo consultar: la base no responde.";

    public async Task<string> BuildAsync(CancellationToken ct)
    {
        var s = await status.BuildAsync(ct);
        var text = new StringBuilder();
        text.AppendLine("Diagnóstico de STR");
        text.AppendLine($"Generado: {Utc(s.CheckedAt)}");
        text.AppendLine($"Versión: {s.Run.Version}. Ambiente: {s.Run.Environment}. Corriendo desde: {Utc(s.Run.StartedAt)}.");

        Section(text, "Salud");
        foreach (var c in s.Components)
            text.AppendLine($"- {c.Name}: {Label(c.State)}. {Sentence(c.Message)}"
                + (c.LastActivityAt is { } at ? $" Última actividad: {Utc(at)}." : ""));

        Section(text, "Sizer, según lo que registró STR");
        var snapshot = sizer.Snapshot();
        text.AppendLine($"- Última llamada: {Call(snapshot.LastCall)}");
        text.AppendLine($"- Última falla: {Call(snapshot.LastFailure)}");
        text.AppendLine($"- Último callback: {Utc(snapshot.LastCallbackAt)}");
        text.AppendLine($"- Última recuperación que trajo lo que el callback no entregó: {Utc(snapshot.LastLateRecoveryAt)}");
        text.AppendLine(snapshot.Subscriptions.Count == 0
            ? "- Suscripciones: ninguna en esta corrida."
            : "- Suscripciones: " + string.Join("; ", snapshot.Subscriptions.Select(
                x => $"{x.EventName} {(x.Accepted ? "aceptada" : "rechazada")} {Utc(x.At)}")) + ".");

        Section(text, "PLC, último latido por estación en esta corrida");
        if (s.PlcHeartbeats.Count == 0) text.AppendLine("Ninguno: el PLC todavía no manda latido, o no ha llegado ninguno desde que STR arrancó.");
        foreach (var h in s.PlcHeartbeats)
            text.AppendLine($"- {h.Station}: {Utc(h.ReceivedAt)}.");

        // De la base: incluye los de antes del último arranque, como los que llegaron justo antes de detener STR.
        Section(text, $"Requests del PLC rechazados (los {FailedLimit} más recientes)");
        if (s.PlcRejections is null) text.AppendLine(WithoutDatabase);
        else if (s.PlcRejections.Count == 0) text.AppendLine("Ninguno.");
        foreach (var r in (s.PlcRejections ?? []).Take(FailedLimit))
            text.AppendLine($"- {Utc(r.At)} {r.StatusCode} {r.Endpoint}" +
                (r.Station is null ? "" : $", estación {r.Station}") +
                (r.RequestId is null ? "" : $", id {r.RequestId}") + $": {Shorten(r.Reason)}");

        Section(text, $"Pesos sin lectura (los {FailedLimit} más recientes sin ligar)");
        await AppendFromDatabase(text, async () =>
        {
            var unlinked = await traceability.UnlinkedWeightsAsync(FailedLimit, ct);
            if (unlinked.Total == 0) text.AppendLine("Ninguno.");
            else text.AppendLine($"{unlinked.Total} en total.");
            foreach (var w in unlinked.Weights)
                text.AppendLine($"- {w.Station}, {w.NetWeightKg.ToString(CultureInfo.InvariantCulture)} kg, pesado {Utc(w.WeighedAt)}" +
                    (w.ReadRequestId is null ? "" : $", lectura {w.ReadRequestId}") + $": {w.Reason}");
        });

        Section(text, $"Decisiones del panel sin lectura (las {FailedLimit} más recientes)");
        await AppendFromDatabase(text, async () =>
        {
            var waiting = await traceability.WaitingDecisionsAsync(FailedLimit, ct);
            if (waiting.Total == 0) text.AppendLine("Ninguna.");
            else text.AppendLine($"{waiting.Total} en total.");
            foreach (var d in waiting.Decisions)
                text.AppendLine($"- {d.Station}, lectura {d.ReadRequestId}: {(d.Released ? "liberar" : "rechazar")}, " +
                    $"decidida {Utc(d.DecidedAt)}" + (d.Operator is null ? "" : $" por {d.Operator}"));
        });

        Section(text, $"Lecturas liberadas a mano desde el CSV del PLC (las {FailedLimit} más recientes)");
        await AppendFromDatabase(text, async () =>
        {
            var csv = await traceability.CsvReadsAsync(FailedLimit, s.CheckedAt, ct);
            if (csv.Total == 0) text.AppendLine("Ninguna.");
            else text.AppendLine($"{csv.Total} en total, {csv.Last30Days} en los últimos 30 días.");
            foreach (var r in csv.Reads)
                text.AppendLine($"- {r.Station}, lectura {r.RequestId}, leída {Utc(r.ReadAt)}: " +
                    (r.LotCode.Length == 0 ? "sin código" : $"lote {r.LotCode}") + (r.Reason is null ? "" : $" ({r.Reason})"));
        });

        Section(text, $"Decisiones del panel con motivo (las {FailedLimit} más recientes)");
        await AppendFromDatabase(text, async () =>
        {
            var noted = await traceability.NotedDecisionsAsync(FailedLimit, ct);
            if (noted.Count == 0) text.AppendLine("Ninguna.");
            foreach (var d in noted)
                text.AppendLine($"- {d.Station}, lectura {d.ReadRequestId}: {(d.Released ? "liberar" : "rechazar")}, " +
                    $"decidida {Utc(d.DecidedAt)}" + (d.Operator is null ? "" : $" por {d.Operator}") +
                    $", {(d.Outcome == ReceptionDecisionOutcome.Ignored ? "ignorada" : "aplicada")}: {d.Note}");
        });

        Section(text, "Recuperación del Sizer (cursor y último recibido por tipo de evento)");
        await AppendFromDatabase(text, async () =>
        {
            var progress = await queries.RecoveryAsync(SizerEventIngestor.Source, ct);
            if (progress.Count == 0) text.AppendLine("Todavía no empieza.");
            foreach (var p in progress)
                text.AppendLine($"- {p.EventType}: cursor {p.Cursor} (movido {Utc(p.UpdatedAt)}), " +
                    $"último recibido {(p.LastReceived?.ToString(CultureInfo.InvariantCulture) ?? "ninguno")}.");
        });

        Section(text, $"Eventos sin procesar (los {FailedLimit} más recientes con algún intento fallido)");
        await AppendFromDatabase(text, async () =>
        {
            var failed = await queries.FailedAsync(FailedLimit, ct);
            if (failed.Count == 0) text.AppendLine("Ninguno.");
            foreach (var m in failed)
                text.AppendLine($"- {m.Source} {m.EventType}" + (m.Sequence is { } id ? $" {id}" : "") +
                    $", recibido {Utc(m.ReceivedAt)}, {m.Attempts} intentos: {Shorten(m.LastError)}");
        });

        Section(text, $"Cuándo no estuvo corriendo STR (últimos {SystemStatus.DowntimeWindow.Days} días)");
        if (s.Downtime is null) text.AppendLine(WithoutDatabase);
        else if (s.Downtime.Count == 0) text.AppendLine("Sin huecos registrados.");
        else
            foreach (var d in s.Downtime)
                text.AppendLine($"- {Utc(d.From)} a {Utc(d.To)}, {(d.Clean ? "se detuvo" : "se cayó (aprox.)")}.");

        Section(text, "Configuración");
        foreach (var section in s.Config)
        {
            text.AppendLine(section.Title);
            foreach (var item in section.Items) text.AppendLine($"- {item.Label}: {item.Value}");
        }
        return text.ToString();
    }

    // El estado ya responde con la base caída; estas secciones también, para que el texto llegue completo a soporte.
    private async Task AppendFromDatabase(StringBuilder text, Func<Task> append)
    {
        try
        {
            await append();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "No se pudo consultar la base para el diagnóstico");
            text.AppendLine(WithoutDatabase);
        }
    }

    private static void Section(StringBuilder text, string title)
    {
        text.AppendLine();
        text.AppendLine(title);
    }

    private static string Label(HealthState state) => state switch
    {
        HealthState.Ok => "bien",
        HealthState.Warn => "atención",
        HealthState.Bad => "falla",
        _ => "sin datos",
    };

    private static string Call(SizerCallOutcome? call) => call is null
        ? "ninguna en esta corrida."
        : $"{call.Operation} {Utc(call.At)}, {(call.Ok ? "bien" : "falló: " + Shorten(call.Error))}";

    private static string Utc(DateTimeOffset? at) =>
        at is { } t ? t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) : "nunca en esta corrida";

    // Algunos mensajes terminan con el error de .NET, sin punto final.
    private static string Sentence(string message) =>
        message.EndsWith('.') || message.EndsWith('…') ? message : message + ".";

    private static string Shorten(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "sin mensaje.";
        var line = string.Join(' ', error.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length <= ErrorLength ? line : line[..ErrorLength] + "…";
    }
}
