namespace Grsms.Application.Common;

/// <summary>
/// 30 November 2026 (docs/41 L5): personal contact details are masked before they are written to the logs, so log files
/// (kept for a year and read by IT) never hold a full email address or phone number. Enough is kept to tell messages apart.
/// </summary>
public static class LogMask
{
    /// <summary>
    /// <c>ama.mensah@gmail.com</c> → <c>a***@gmail.com</c>. Several addresses (separated by , or ;) are masked one by one.
    /// Anything that is not an address is masked whole.
    /// </summary>
    public static string Email(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "(none)";
        var parts = value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(", ", parts.Select(One));

        static string One(string address)
        {
            var at = address.LastIndexOf('@');
            if (at <= 0 || at == address.Length - 1) return "***";
            return $"{address[0]}***{address[at..]}";
        }
    }

    /// <summary><c>+233241234567</c> → <c>******4567</c>: only the last four digits are kept.</summary>
    public static string Phone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "(none)";
        var digits = new string(value.Where(char.IsDigit).ToArray());
        return digits.Length <= 4 ? "***" : $"******{digits[^4..]}";
    }
}
