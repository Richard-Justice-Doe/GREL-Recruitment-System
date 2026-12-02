using System.Text;

namespace Grsms.Application.Common;

/// <summary>
/// 2 Dec 2026: not every GREL employee has an email, but a GRSMS account needs a unique one. The Employee API import gives such
/// people an address made from their staff number on the reserved ".invalid" domain (it can never receive mail), and GRSMS never
/// sends to it. HR replaces it with the person's own email in User management when they have one.
/// </summary>
public static class PlaceholderEmail
{
    public const string Domain = "no-email.grsms.invalid";

    /// <summary>e.g. "10000004@no-email.grsms.invalid". Characters not allowed in an address become "_".</summary>
    public static string For(string staffNumber)
    {
        var local = new StringBuilder();
        foreach (var c in staffNumber.Trim().ToLowerInvariant())
            local.Append(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        return $"{local.ToString().Trim('.')}@{Domain}";
    }

    public static bool Is(string? email) =>
        email is not null && email.Trim().EndsWith("@" + Domain, StringComparison.OrdinalIgnoreCase);
}
