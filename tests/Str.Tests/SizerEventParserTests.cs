using Str.Integrations.Sizer;

namespace Str.Tests;

public class SizerEventParserTests
{
    private const string Single =
        """{"Id":15,"EventName":"PackComplete","EventTime":"2026-11-25T12:00:00-07:00","EventArgs":{"PackId":"900","BatchGuid":"abc","OutletId":"1"}}""";

    [Fact]
    public void Parses_a_single_event()
    {
        Assert.True(SizerEventParser.TryParse(Single, out var events));

        var e = Assert.Single(events);
        Assert.Equal(15, e.Id);
        Assert.Equal("PackComplete", e.EventName);
        Assert.Equal("2026-11-25T12:00:00-07:00", e.EventTime);
        Assert.Equal("900", e.Arg("PackId"));
        Assert.Equal("900", e.Arg("packid"));
        Assert.Null(e.Arg("NoExiste"));
    }

    [Fact]
    public void Parses_a_list_of_events()
    {
        Assert.True(SizerEventParser.TryParse($"[{Single},{Single}]", out var events));
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public void Parses_the_long_polling_envelope()
    {
        var body = $$"""{"Events":[{{Single}}],"LatestEventIdProcessed":15}""";

        Assert.True(SizerEventParser.TryParse(body, out var events));
        Assert.Single(events);
    }

    [Fact]
    public void Parses_an_event_wrapped_in_a_single_property()
    {
        var body = $$"""{"serviceEvent":{{Single}}}""";

        Assert.True(SizerEventParser.TryParse(body, out var events));
        Assert.Single(events);
    }

    [Fact]
    public void Parses_event_args_given_as_key_value_pairs()
    {
        var body = """{"Id":1,"EventName":"BatchChange","EventArgs":[{"Key":"BatchId","Value":"7"}]}""";

        Assert.True(SizerEventParser.TryParse(body, out var events));
        Assert.Equal("7", Assert.Single(events).Arg("BatchId"));
    }

    [Fact]
    public void An_empty_list_is_valid_and_has_no_events()
    {
        Assert.True(SizerEventParser.TryParse("[]", out var events));
        Assert.Empty(events);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es json")]
    [InlineData("5")]
    [InlineData("""{"foo":1,"bar":2}""")]
    public void Rejects_bodies_that_are_not_events(string body)
    {
        Assert.False(SizerEventParser.TryParse(body, out _));
    }

    [Fact]
    public void Serialize_round_trips()
    {
        SizerEventParser.TryParse(Single, out var events);

        var again = SizerEventParser.ParseSingle(SizerEventParser.Serialize(events[0]));

        Assert.NotNull(again);
        Assert.Equal(events[0].Id, again.Id);
        Assert.Equal(events[0].EventName, again.EventName);
        Assert.Equal("abc", again.Arg("BatchGuid"));
    }
}

public class SizerEventKeysTests
{
    private static SizerEvent Event(string name, long id, string? time, params (string Key, string Value)[] args) =>
        new(id, name, time, args.ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase));

    [Theory]
    [InlineData("BatchNames", "7")]
    [InlineData("BatchName", "")]
    public void The_lot_name_of_a_pack_comes_without_extra_spaces(string arg, string batchIds)
    {
        // Con la lista de lotes y sin ella: el nombre tiene que coincidir con el código del lote en STR.
        var e = Event("PackComplete", 15, "t1", ("BatchId", "7"), ("BatchIds", batchIds), (arg, " L-050 "));

        Assert.Equal("L-050", Assert.Single(SizerPacks.ToPackCompleted(e).Lots).BatchName);
    }

    [Fact]
    public void Pack_key_uses_batch_guid_and_pack_id()
    {
        var e = Event("PackComplete", 15, "t1", ("BatchGuid", "abc"), ("PackId", "900"));

        Assert.Equal("PackComplete:abc:900", SizerEventKeys.For(e));
    }

    [Fact]
    public void Same_pack_with_another_event_id_has_the_same_key()
    {
        var first = Event("PackComplete", 15, "t1", ("BatchGuid", "abc"), ("PackId", "900"));
        var resent = Event("PackComplete", 16, "t2", ("BatchGuid", "abc"), ("PackId", "900"));

        Assert.Equal(SizerEventKeys.For(first), SizerEventKeys.For(resent));
    }

    [Fact]
    public void Pack_without_batch_guid_falls_back_to_the_general_key()
    {
        var e = Event("PackComplete", 15, "t1", ("PackId", "900"));

        Assert.Equal("PackComplete:15:t1", SizerEventKeys.For(e));
    }

    [Fact]
    public void General_key_includes_the_event_time()
    {
        var before = Event("BatchChange", 3, "2026-11-25T10:00:00");
        var afterRestart = Event("BatchChange", 3, "2026-11-26T08:00:00");

        Assert.NotEqual(SizerEventKeys.For(before), SizerEventKeys.For(afterRestart));
    }

    // Formas vistas en la prueba del simulador (3 de diciembre de 2026): el callback trae 7 decimales y GetEvents
    // ninguno. No se sabe si GetEvents trunca o redondea, así que se prueban las dos.
    [Theory]
    [InlineData("2026-12-03T12:55:45-08:00")]
    [InlineData("2026-12-03T12:55:46-08:00")]
    public void Batch_event_has_the_same_key_by_callback_and_by_GetEvents(string getEventsTime)
    {
        var guid = ("BatchGuid", "52a143c4-1baa-46b8-b77a-b51500d47802");
        var stage = ("Stage", "Weigh bridge");
        var callback = Event("BatchChange", 2688, "2026-12-03T12:55:45.7073429-08:00", ("BatchId", "2693"), guid, stage);
        var recovered = Event("BatchChange", 2688, getEventsTime, ("BatchId", "2693"), guid, stage);

        Assert.Equal(SizerEventKeys.For(callback), SizerEventKeys.For(recovered));
    }

    [Fact]
    public void Batch_event_with_a_repeated_id_after_a_reset_is_another_event()
    {
        var before = Event("BatchStageChanged", 1, "2026-12-03T12:53:44.8989596-08:00", ("BatchGuid", "lote-a"));
        var afterReset = Event("BatchStageChanged", 1, "2026-12-04T07:10:02.1234567-08:00", ("BatchGuid", "lote-b"));

        Assert.NotEqual(SizerEventKeys.For(before), SizerEventKeys.For(afterReset));
    }

    [Fact]
    public void Two_stages_of_the_same_batch_with_a_repeated_id_after_a_reset_are_two_events()
    {
        // El Sizer reinicia su numeración a mitad del lote: la etapa siguiente vuelve a salir con id 1.
        var infeed = Event("BatchStageChanged", 1, "2026-12-03T12:53:44.8989596-08:00",
            ("BatchGuid", "lote-a"), ("Stage", "Infeed"));
        var weighBridge = Event("BatchStageChanged", 1, "2026-12-03T12:55:44.9135978-08:00",
            ("BatchGuid", "lote-a"), ("Stage", "Weigh bridge"));

        Assert.NotEqual(SizerEventKeys.For(infeed), SizerEventKeys.For(weighBridge));
    }

    [Fact]
    public void The_batch_change_key_does_not_depend_on_how_the_stage_arrives()
    {
        // No se ha visto cómo llega Stage por GetEvents: si llegara distinto, el BatchChange no debe tener dos claves.
        var guid = ("BatchGuid", "52a143c4-1baa-46b8-b77a-b51500d47802");
        var callback = Event("BatchChange", 2688, "2026-12-03T12:55:45.7073429-08:00", guid, ("Stage", "Weigh bridge"));
        var recovered = Event("BatchChange", 2688, "2026-12-03T12:55:45-08:00", guid, ("Stage", "1"));
        var withoutStage = Event("BatchChange", 2688, "2026-12-03T12:55:45-08:00", guid);

        Assert.Equal(SizerEventKeys.For(callback), SizerEventKeys.For(recovered));
        Assert.Equal(SizerEventKeys.For(callback), SizerEventKeys.For(withoutStage));
    }

    [Fact]
    public void A_guid_of_zeros_means_nothing_and_the_key_falls_back_to_the_time()
    {
        var zeros = ("BatchGuid", "00000000-0000-0000-0000-000000000000");
        var before = Event("BatchChange", 3, "2026-11-25T10:00:00", zeros);
        var afterRestart = Event("BatchChange", 3, "2026-11-26T08:00:00", zeros);

        Assert.NotEqual(SizerEventKeys.For(before), SizerEventKeys.For(afterRestart));
    }

    [Fact]
    public void Event_without_batch_guid_matches_when_GetEvents_truncates_the_time()
    {
        var callback = Event("OtroEvento", 9, "2026-12-03T13:01:57.4400000-08:00");
        var recovered = Event("OtroEvento", 9, "2026-12-03T13:01:57-08:00");

        Assert.Equal(SizerEventKeys.For(callback), SizerEventKeys.For(recovered));
    }
}
