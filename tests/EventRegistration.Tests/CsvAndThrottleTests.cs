using Microsoft.Extensions.Configuration;
using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Tests.Fakes;

namespace EventRegistration.Tests;

public class CsvExporterTests
{
    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\")", "\"'=HYPERLINK(\"\"http://evil\"\")\"")]
    [InlineData("+91 98765", "\"'+91 98765\"")]
    [InlineData("-2+3", "\"'-2+3\"")]
    [InlineData("@SUM(A1)", "\"'@SUM(A1)\"")]
    [InlineData("Plain, text", "\"Plain, text\"")]
    [InlineData("", "\"\"")]
    public void Quotes_cells_and_defuses_formulas(string input, string expected) =>
        Assert.Equal(expected, CsvExporter.Cell(input));

    [Fact]
    public void Exports_header_and_rows()
    {
        var csv = CsvExporter.Export(new[]
        {
            new Registration { Id = 1, Name = "=cmd", Email = "a@example.com", PhoneNumber = "9876543210", College = "DEI", Department = "CSE", Year = 3, CreatedAt = DateTimeOffset.UnixEpoch },
        }, new SiteOptions());
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("\"Id\",\"Name\",\"Email\"", lines[0]);
        Assert.Contains("\"'=cmd\"", lines[1]);
    }
}

public class LoginThrottleTests
{
    [Fact]
    public void Locks_out_after_repeated_failures_then_recovers()
    {
        var clock = new ManualTimeProvider();
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++) throttle.RecordFailure("1.2.3.4");
        Assert.False(throttle.IsLockedOut("1.2.3.4", out _));

        throttle.RecordFailure("1.2.3.4");
        Assert.True(throttle.IsLockedOut("1.2.3.4", out var remaining));
        Assert.True(remaining > TimeSpan.Zero);
        Assert.False(throttle.IsLockedOut("5.6.7.8", out _));

        clock.Advance(LoginThrottle.Lockout + TimeSpan.FromSeconds(1));
        Assert.False(throttle.IsLockedOut("1.2.3.4", out _));
    }

    [Fact]
    public void Success_clears_failures()
    {
        var throttle = new LoginThrottle(new ManualTimeProvider());
        for (var i = 0; i < LoginThrottle.MaxFailures - 1; i++) throttle.RecordFailure("ip");
        throttle.RecordSuccess("ip");
        throttle.RecordFailure("ip");
        Assert.False(throttle.IsLockedOut("ip", out _));
    }

    [Fact]
    public void Admin_password_check()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ADMIN_PASSWORD"] = "correct-horse-battery" }).Build();
        var auth = new AdminAuth(config);
        Assert.True(auth.Enabled);
        Assert.True(auth.Verify("correct-horse-battery"));
        Assert.False(auth.Verify("wrong"));
        Assert.False(auth.Verify(null));

        var shortPw = new AdminAuth(new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ADMIN_PASSWORD"] = "short" }).Build());
        Assert.False(shortPw.Enabled);
        Assert.False(shortPw.Verify("short"));
    }
}
