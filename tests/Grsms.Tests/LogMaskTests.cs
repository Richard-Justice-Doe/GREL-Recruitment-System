using Grsms.Application.Common;

namespace Grsms.Tests;

/// <summary>docs/41 L5: contact details are masked before they reach the logs.</summary>
public class LogMaskTests
{
    [Theory]
    [InlineData("ama.mensah@gmail.com", "a***@gmail.com")]
    [InlineData("a@grel.com", "a***@grel.com")]
    [InlineData("hr@grel.com; it@grel.com", "h***@grel.com, i***@grel.com")]
    [InlineData("not-an-address", "***")]
    [InlineData("@grel.com", "***")]
    [InlineData("ama@", "***")]
    [InlineData("", "(none)")]
    [InlineData(null, "(none)")]
    public void Email_keeps_only_first_letter_and_domain(string? input, string expected) =>
        Assert.Equal(expected, LogMask.Email(input));

    [Theory]
    [InlineData("+233241234567", "******4567")]
    [InlineData("024 123 4567", "******4567")]
    [InlineData("123", "***")]
    [InlineData(" ", "(none)")]
    [InlineData(null, "(none)")]
    public void Phone_keeps_only_last_four_digits(string? input, string expected) =>
        Assert.Equal(expected, LogMask.Phone(input));
}
