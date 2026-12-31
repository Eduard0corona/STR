namespace Str.Infrastructure.Appearance;

/// <summary>
/// El tema de color del dashboard, uno para toda la planta (ADR 0028). Una sola fila: la crea la migración y la base no
/// admite otra, así que no hay dos temas vigentes ni una carrera al elegir el primero.
/// </summary>
public sealed class PlantTheme
{
    public const int OnlyId = 1;
    public const int MaxTheme = 50;
    public const string Default = "petroleo";

    /// <summary>
    /// Los temas que se pueden elegir, con el nombre que ve la gente. Es una lista cerrada, no colores libres: cada uno tiene su paleta en
    /// web/src/themes.css, con el contraste revisado por ThemePaletteTests.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        [Default] = "Petróleo",
        ["cobalto"] = "Cobalto",
        ["ciruela"] = "Ciruela",
        ["grafito"] = "Grafito",
        ["noche"] = "Noche",
        ["contraste"] = "Alto contraste",
    };

    private PlantTheme() { }

    public int Id { get; private set; } = OnlyId;
    public string Theme { get; private set; } = Default;
    public string? ChangedBy { get; private set; }
    public DateTimeOffset? ChangedAt { get; private set; }

    public void Change(string theme, string by, DateTimeOffset now)
    {
        if (!Names.ContainsKey(theme)) throw new ArgumentOutOfRangeException(nameof(theme), theme, "No es un tema de STR.");
        Theme = theme;
        ChangedBy = by;
        ChangedAt = now;
    }
}
