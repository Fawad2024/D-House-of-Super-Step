using System.IO.Compression;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Support;
using Apex.SolePOS.Infrastructure.Environment;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Apex.SolePOS.UnitTests.Application;

/// <summary>What leaves the shop in a support package: state and errors, never credentials or people.</summary>
public sealed class SupportPackageTests
{
    private static readonly string[] MustNotAppear = ["MyPassword1", "Bilal", "45,000", "DH-000012", "Fatima", "4445556"];
    private static readonly string[] MustAppear = ["1.0.0", "integrity check passed", "5.0 MB", "23-Dec-2026", "Authorised", "4.0 GB", "EPSON TM-T20: ready"];

    /// <summary>The program's own formatter, written straight to a file.</summary>
    private sealed class FileSink(string path) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            using var writer = File.AppendText(path);
            new SupportLogFormatter().Format(logEvent, writer);
        }
    }

    [Theory]
    [InlineData("Server=db;Password=Sup3r Secret;User=pos", "Sup3r")]
    [InlineData("pin: 483920 was wrong", "483920")]
    [InlineData("Authorization: Bearer abc.def-123", "abc.def")]
    [InlineData("https://owner:hunter2@example.com/x", "hunter2")]
    [InlineData("Customer 'Bilal Ahmed' not found", "Bilal")]
    [InlineData("Mail to bilal.ahmed@example.com failed", "bilal")]
    [InlineData("Call 0333-4445556 now", "4445556")]
    [InlineData("Call +92 333 444 5556 now", "444")]
    [InlineData("CNIC 54400-1234567-1", "1234567")]
    [InlineData("IBAN PK36 SCBL 0000 0011 2345 6702", "SCBL")]
    [InlineData(@"Access to C:\Users\Fatima Khan\Desktop\list.xlsx denied", "Fatima")]
    [InlineData(@"\\OFFICE-PC\Backups is offline", "OFFICE")]
    public void Private_details_are_removed(string text, string secret)
    {
        var clean = SupportRedactor.Redact(text);
        Assert.DoesNotContain(secret, clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(SupportRedactor.Removed, clean, StringComparison.Ordinal);
    }

    [Fact]
    public void Useful_technical_text_stays()
    {
        Assert.Equal("Disk I/O error 10 at step 3", SupportRedactor.Redact("Disk I/O error 10 at step 3"));
        Assert.Contains("UNIQUE constraint failed: Customers.Phone", SupportRedactor.Redact("SQLite Error 19: 'UNIQUE constraint failed: Customers.Phone'."), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_package_holds_the_report_and_the_value_free_log_only()
    {
        var folder = Directory.CreateTempSubdirectory("apex-support").FullName;
        try
        {
            using (var log = new LoggerConfiguration().WriteTo.Sink(new FileSink(Path.Combine(folder, "support-20261224.log"))).CreateLogger())
            {
                log.Warning("Login failed for unknown username {Username}", "MyPassword1");
                log.Error(Thrown(new AppValidationException("Bilal Ahmed owes Rs 45,000", new IOException(@"Could not find 'C:\Users\Fatima\a.xlsx'"))), "Receipt {Number} for {Customer} did not print", "DH-000012", "Bilal Ahmed");
            }

            // The full log is not part of a package, whatever it holds.
            await File.WriteAllTextAsync(Path.Combine(folder, "desktop-20261224.log"), "Sale to Bilal Ahmed", TestContext.Current.CancellationToken);
            // A line that should never be there is still cleaned on the way in.
            await File.WriteAllTextAsync(Path.Combine(folder, "support-20261223.log"), "2026-12-23T09:15:02Z Error X: phone 0333-4445556\n", TestContext.Current.CancellationToken);

            var path = Path.Combine(folder, "out.zip");
            await SupportPackage.WriteAsync(path, "REPORT", SupportPackage.LogFiles(folder), TestContext.Current.CancellationToken);
            await using var zip = await ZipFile.OpenReadAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(["diagnostics.txt", "logs/support-20261223.log", "logs/support-20261224.log"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
            var all = string.Empty;
            foreach (var entry in zip.Entries)
            {
                using var reader = new StreamReader(await entry.OpenAsync(TestContext.Current.CancellationToken));
                all += await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            }

            Assert.All(MustNotAppear, s => Assert.DoesNotContain(s, all, StringComparison.Ordinal));
            Assert.Contains("Login failed for unknown username {Username}", all, StringComparison.Ordinal);
            Assert.Contains("AppValidationException", all, StringComparison.Ordinal);
            Assert.Contains("caused by System.IO.IOException", all, StringComparison.Ordinal);
            Assert.Contains("2026-12-23T09:15:02Z", all, StringComparison.Ordinal);
            Assert.Contains("SupportPackageTests.cs:line", all, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\tests\", all, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_report_says_what_support_needs()
    {
        var system = new SystemDiagnostics("1.0.0", "SQLite", 5 * 1024 * 1024, 40, "20261222125211_Licensing", true, null,
            new DateTime(2026, 12, 23, 16, 0, 0, DateTimeKind.Utc), false, null, "Authorised", new DateTime(2026, 12, 24, 5, 0, 0, DateTimeKind.Utc));
        var computer = new ComputerDiagnostics("1.0.0", "Standalone PC", "Windows 11", ".NET 10", 4L * 1024 * 1024 * 1024, 90L * 1024 * 1024 * 1024,
            [new("Receipt printer", "EPSON TM-T20: ready")]);
        var report = SupportPackage.Report(system, computer, new DisplayTimeZone("Asia/Karachi"));
        Assert.All(MustAppear, s => Assert.Contains(s, report, StringComparison.Ordinal));
        Assert.Contains("could not be read", SupportPackage.Report(null, computer, new DisplayTimeZone("Asia/Karachi")), StringComparison.Ordinal);
        Assert.DoesNotContain(Environment.MachineName, report, StringComparison.OrdinalIgnoreCase);
    }

    private static Exception Thrown(Exception exception)
    {
        try
        {
            throw exception;
        }
        catch (Exception ex) when (ReferenceEquals(ex, exception))
        {
            return ex;
        }
    }
}
