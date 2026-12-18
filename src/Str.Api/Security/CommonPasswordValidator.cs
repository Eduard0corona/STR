using System.Reflection;
using Microsoft.AspNetCore.Identity;
using Str.Infrastructure.Identity;

namespace Str.Api.Security;

/// <summary>
/// Rechaza las contraseñas fáciles de adivinar. La lista es Passwords/Common-Credentials/10k-most-common.txt de SecLists
/// (Daniel Miessler y otros, licencia MIT). Con el mínimo de 12 caracteres casi ninguna de la lista pesa sola, así que
/// también se rechaza la que, sin los números o símbolos del final, es una de la lista («password1234»), la que contiene
/// el nombre de usuario y la de un solo carácter repetido.
/// </summary>
public sealed class CommonPasswordValidator : IPasswordValidator<StrUser>
{
    private static readonly Lazy<HashSet<string>> Common = new(Load);

    private static HashSet<string> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Str.Api.Security.common-passwords.txt")
            ?? throw new InvalidOperationException("Falta la lista de contraseñas comunes en el ensamblado.");
        using var reader = new StreamReader(stream);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0) set.Add(line.Trim());
        return set;
    }

    public Task<IdentityResult> ValidateAsync(UserManager<StrUser> manager, StrUser user, string? password)
    {
        if (string.IsNullOrEmpty(password)) return Task.FromResult(IdentityResult.Success);
        var errors = new List<IdentityError>();
        var stem = password.TrimEnd(c => !char.IsLetter(c));
        if (Common.Value.Contains(password) || (stem.Length >= 4 && Common.Value.Contains(stem)))
            errors.Add(new IdentityError { Code = "CommonPassword", Description = "Esa contraseña es muy común. Usa otra." });
        if (!string.IsNullOrEmpty(user.UserName) && password.Contains(user.UserName, StringComparison.OrdinalIgnoreCase))
            errors.Add(new IdentityError { Code = "ContainsUserName", Description = "La contraseña no puede llevar el nombre de usuario." });
        if (password.Distinct().Count() == 1)
            errors.Add(new IdentityError { Code = "RepeatedCharacter", Description = "La contraseña no puede ser un solo carácter repetido." });
        return Task.FromResult(errors.Count == 0 ? IdentityResult.Success : IdentityResult.Failed([.. errors]));
    }
}

internal static class StringExtensions
{
    public static string TrimEnd(this string s, Func<char, bool> trim)
    {
        var end = s.Length;
        while (end > 0 && trim(s[end - 1])) end--;
        return s[..end];
    }
}
