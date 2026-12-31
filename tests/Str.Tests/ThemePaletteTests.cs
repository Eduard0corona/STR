using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Str.Infrastructure.Appearance;

namespace Str.Tests;

/// <summary>
/// Las paletas de web/src/themes.css (ADR 0028). El frontend no tiene pruebas propias, y un color mal puesto se vería en
/// el monitor de la línea: aquí se lee el CSS de verdad y se mide su contraste con la fórmula de WCAG 2.
/// </summary>
public sealed partial class ThemePaletteTests
{
    private static string WebSource(string file, [CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "web", "src", file));

    private static readonly Dictionary<string, Dictionary<string, string>> Palettes = ThemeBlock().Matches(WebSource("themes.css"))
        .ToDictionary(m => m.Groups["id"].Value, m => Variable().Matches(m.Groups["body"].Value)
            .ToDictionary(v => v.Groups["name"].Value, v => v.Groups["value"].Value));

    [GeneratedRegex("""\[data-theme="(?<id>[a-z]+)"\]\s*\{(?<body>[^}]*)\}""")]
    private static partial Regex ThemeBlock();

    [GeneratedRegex("--(?<name>[a-z-]+):\\s*(?<value>#[0-9a-f]{6});")]
    private static partial Regex Variable();

    [GeneratedRegex("""id: "(?<id>[a-z]+)", name: "(?<name>[^"]+)""")]
    private static partial Regex ListedTheme();

    public static TheoryData<string> Themes => [.. PlantTheme.Names.Keys];

    [Fact]
    public void The_api_the_palettes_and_the_picker_list_the_same_themes()
    {
        var picker = ListedTheme().Matches(WebSource("theme.ts")).ToDictionary(m => m.Groups["id"].Value, m => m.Groups["name"].Value);

        Assert.Equal(PlantTheme.Names.Keys.Order(), Palettes.Keys.Order());
        Assert.Equal(PlantTheme.Names.OrderBy(t => t.Key), picker.OrderBy(t => t.Key));
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void Every_theme_defines_every_color(string theme) =>
        Assert.Equal(Palettes[PlantTheme.Default].Keys.Order(), Palettes[theme].Keys.Order());

    [Theory]
    [MemberData(nameof(Themes))]
    public void Text_and_fields_can_be_read_in_every_theme(string theme)
    {
        (string Color, string On, double Minimum)[] pairs =
        [
            ("ink", "surface", 4.5), ("ink", "bg", 4.5), ("muted", "surface", 4.5), ("muted", "bg", 4.5),
            ("accent", "surface", 4.5), ("accent", "bg", 4.5), ("on-accent", "accent", 4.5),
            ("ok", "ok-soft", 4.5), ("warn", "warn-soft", 4.5), ("bad", "bad-soft", 4.5),
            // Las tarjetas de Salud en rojo y de «¿Quitar?» llevan texto normal y secundario sobre el color suave.
            ("ink", "bad-soft", 4.5), ("muted", "bad-soft", 4.5), ("ink", "warn-soft", 4.5), ("muted", "warn-soft", 4.5),
            ("control", "surface", 3), ("control", "bg", 3),
        ];
        var p = Palettes[theme];

        var low = pairs.Select(x => (x.Color, x.On, x.Minimum, Ratio: Contrast(p[x.Color], p[x.On])))
            .Where(x => x.Ratio < x.Minimum)
            .Select(x => $"--{x.Color} sobre --{x.On}: {x.Ratio:0.00}, mínimo {x.Minimum}");

        Assert.Empty(low);
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void The_accent_is_not_taken_for_a_state(string theme)
    {
        var p = Palettes[theme];
        // Distancia en OKLab × 100. El verde de una marca (#2e7d32) queda a 6 del verde de «Validado».
        foreach (var state in new[] { "ok", "warn", "bad" })
            Assert.True(Distance(p["accent"], p[state]) >= 9.5,
                $"El acento de «{theme}» se parece a --{state}: {Distance(p["accent"], p[state]):0.0}");
    }

    private static double[] Linear(string hex) =>
        [.. new[] { 1, 3, 5 }.Select(i => int.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0)
            .Select(c => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4))];

    private static double Contrast(string a, string b)
    {
        static double Luminance(double[] c) => 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
        var (x, y) = (Luminance(Linear(a)), Luminance(Linear(b)));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Distance(string a, string b)
    {
        static double[] Lab(double[] c)
        {
            var l = Math.Cbrt(0.4122214708 * c[0] + 0.5363325363 * c[1] + 0.0514459929 * c[2]);
            var m = Math.Cbrt(0.2119034982 * c[0] + 0.6806995451 * c[1] + 0.1073969566 * c[2]);
            var s = Math.Cbrt(0.0883024619 * c[0] + 0.2817188376 * c[1] + 0.6299787005 * c[2]);
            return
            [
                0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s,
            ];
        }
        return 100 * Math.Sqrt(Lab(Linear(a)).Zip(Lab(Linear(b)), (x, y) => (x - y) * (x - y)).Sum());
    }
}
