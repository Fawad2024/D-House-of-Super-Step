using System.IO.Compression;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Auditing;
using Apex.SolePOS.Domain.Settings;
using Apex.SolePOS.Infrastructure.Security;
using Apex.SolePOS.Infrastructure.Spreadsheets;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace Apex.SolePOS.UnitTests;

/// <summary>Prompt 24: log redaction, spreadsheet upload limits and the audit value helpers.</summary>
public sealed class SecurityHardeningTests
{
    private sealed class Collector : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static string Render(Action<ILogger> write)
    {
        var sink = new Collector();
        using (var logger = new LoggerConfiguration().Enrich.With<SensitiveLogRedactor>().WriteTo.Sink(sink).CreateLogger())
        {
            write(logger);
        }

        var logEvent = Assert.Single(sink.Events);
        return logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Select(p => $"{p.Key}={p.Value}"));
    }

    [Fact]
    public void Passwords_pins_tokens_and_keys_never_reach_the_log()
    {
        var text = Render(l => l.Information("Sign-in {Username} {Password} {NewPin} {AccessToken} {ApiKey} {ClientSecret}",
            "cashier1", "Hunter-2026", "4321", "abc.def.ghi", "K-998877", "s3cr3t-value"));
        Assert.Contains("cashier1", text, StringComparison.Ordinal);
        foreach (var secret in new[] { "Hunter-2026", "4321", "abc.def.ghi", "K-998877", "s3cr3t-value" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Connection_string_passwords_and_bearer_tokens_are_masked_inside_text()
    {
        var text = Render(l => l.Warning("Could not connect with {Connection}; header {Header}",
            "Host=db;Username=apex;Password=Very$ecret;SSL Mode=Require", "Authorization: Bearer eyJhbGciOi.payload.sig"));
        Assert.DoesNotContain("Very$ecret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOi", text, StringComparison.Ordinal);
        Assert.Contains("Username=apex", text, StringComparison.Ordinal);
        Assert.Contains("SSL Mode=Require", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_inside_logged_objects_are_masked_too()
    {
        var text = Render(l => l.Information("Request {@Request}", new { Username = "owner", Password = "Owner-Pass-1", Pin = "2468" }));
        Assert.Contains("owner", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Owner-Pass-1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("2468", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Password", true)]
    [InlineData("newPassword", true)]
    [InlineData("Pin", true)]
    [InlineData("ManagerPin", true)]
    [InlineData("ApiKey", true)]
    [InlineData("RefreshToken", true)]
    [InlineData("Credentials", true)]
    [InlineData("IdempotencyKey", false)]
    [InlineData("Pinned", false)]
    [InlineData("Shipping", false)]
    [InlineData("Username", false)]
    [InlineData("Number", false)]
    public void Sensitive_names_are_recognised(string name, bool sensitive) =>
        Assert.Equal(sensitive, SensitiveLogRedactor.IsSensitiveName(name));

    [Fact]
    public void Ordinary_log_values_are_left_alone()
    {
        var text = Render(l => l.Information("{User} posted sale {Number} with key {IdempotencyKey}", "cashier1", "S-000123", "5f1c"));
        Assert.Contains("S-000123", text, StringComparison.Ordinal);
        Assert.Contains("5f1c", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Spreadsheets_larger_than_the_limit_are_refused_before_they_are_opened()
    {
        using var big = new MemoryStream(new byte[ProductSpreadsheet.MaxFileBytes + 1]);
        var ex = Assert.Throws<AppValidationException>(() => new ProductSpreadsheet().Read(big));
        Assert.Contains("larger than", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_zip_bomb_disguised_as_a_workbook_is_refused()
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var part = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.SmallestSize).Open();
            var zeros = new byte[1024 * 1024];
            for (var i = 0; i < (ProductSpreadsheet.MaxUnpackedBytes / zeros.Length) + 2; i++)
            {
                part.Write(zeros);
            }
        }

        Assert.True(file.Length < ProductSpreadsheet.MaxFileBytes);
        file.Position = 0;
        var ex = Assert.Throws<AppValidationException>(() => new ProductSpreadsheet().Read(file));
        Assert.Contains("unusually large", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_not_a_workbook_gets_a_plain_message()
    {
        using var text = new MemoryStream("Article,Name\n1056,Heel"u8.ToArray());
        var ex = Assert.Throws<AppValidationException>(() => new ProductSpreadsheet().Read(text));
        Assert.Contains(".xlsx", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_values_are_written_as_name_value_pairs_and_costs_are_hidden_on_request()
    {
        var json = AuditValues.Of(("Retail price", 4500m), (AuditValues.CostPrefix + " (purchase)", 2600m), ("Active", true), ("Skipped", null));
        Assert.Equal("Retail price: 4500.00\nCost (purchase): 2600.00\nActive: Yes", AuditLogService.Lines(json, seesCosts: true)!.ReplaceLineEndings("\n"));
        Assert.Equal($"Retail price: 4500.00\nCost (purchase): {AuditLogService.Hidden}\nActive: Yes",
            AuditLogService.Lines(json, seesCosts: false)!.ReplaceLineEndings("\n"));
        Assert.Null(AuditValues.Of(("Nothing", null)));
        Assert.Null(AuditLogService.Lines(null, seesCosts: true));
    }

    [Fact]
    public void Long_audit_details_are_cut_to_the_column_sizes()
    {
        var entry = new AuditLogEntry(DateTime.UtcNow, null, "owner", AuditActions.SettingsChanged, null, null, null, "PC1")
            .With(reason: new string('r', 900), approvedBy: new string('a', 300));
        entry.SetWorkstation(Guid.CreateVersion7(), new string('c', 300));
        Assert.Equal(AuditLogEntry.ReasonMaxLength, entry.Reason!.Length);
        Assert.Equal(AuditLogEntry.ApprovedByMaxLength, entry.ApprovedBy!.Length);
        Assert.Equal(AuditLogEntry.CounterMaxLength, entry.Counter!.Length);
    }

    [Theory]
    [InlineData(AppSettingKeys.BackupPassword, true)]
    [InlineData(AppSettingKeys.EmailSecret, true)]
    [InlineData(AppSettingKeys.FbrSecret, true)]
    [InlineData(AppSettingKeys.MaxDiscountPercent, false)]
    public void Secret_settings_are_recognised(string key, bool secret) => Assert.Equal(secret, AppSettingKeys.IsSecret(key));
}
