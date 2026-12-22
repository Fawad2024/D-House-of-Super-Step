using System.Security.Cryptography;
using Apex.SolePOS.Application.Backups;
using Apex.SolePOS.Application.Common;
using Apex.SolePOS.Application.Services;
using Apex.SolePOS.Domain.Settings;

namespace Apex.SolePOS.UnitTests;

/// <summary>Backup encryption, packages, the schedule and the backup settings rules.</summary>
public sealed class BackupTests : IDisposable
{
    private const string Password = "Shop-Backup-2026";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "apex-backup-tests-" + Guid.NewGuid().ToString("N"));

    public BackupTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Write(string name, byte[] data)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] RandomData(int length) => RandomNumberGenerator.GetBytes(length);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData((1 << 20) - 1)]
    [InlineData(1 << 20)]
    [InlineData((3 << 20) + 17)] // several chunks
    public void Encryption_round_trips_any_length(int length)
    {
        var data = RandomData(length);
        var plain = Write("plain.bin", data);
        var sealedFile = Path.Combine(_folder, "sealed.bin");
        var back = Path.Combine(_folder, "back.bin");

        BackupEncryption.Encrypt(plain, sealedFile, Password);
        Assert.True(BackupEncryption.IsEncrypted(sealedFile));
        Assert.False(BackupEncryption.IsEncrypted(plain));
        BackupEncryption.Decrypt(sealedFile, back, Password);

        Assert.Equal(data, File.ReadAllBytes(back));
    }

    [Fact]
    public void A_wrong_password_a_changed_byte_a_cut_file_or_added_bytes_are_all_refused()
    {
        var plain = Write("plain.bin", RandomData((2 << 20) + 5));
        var sealedFile = Path.Combine(_folder, "sealed.bin");
        BackupEncryption.Encrypt(plain, sealedFile, Password);
        var bytes = File.ReadAllBytes(sealedFile);
        var output = Path.Combine(_folder, "out.bin");

        var wrong = Assert.Throws<AppValidationException>(() => BackupEncryption.Decrypt(sealedFile, output, "Another-Password"));
        Assert.Contains("password", wrong.Message, StringComparison.Ordinal);

        var changed = (byte[])bytes.Clone();
        changed[^100] ^= 1;
        Assert.Throws<AppValidationException>(() => BackupEncryption.Decrypt(Write("changed.bin", changed), output, Password));
        Assert.Throws<AppValidationException>(() => BackupEncryption.Decrypt(Write("cut.bin", bytes[..^(1 << 20)]), output, Password));
        Assert.Throws<AppValidationException>(() => BackupEncryption.Decrypt(Write("longer.bin", [.. bytes, 1, 2, 3]), output, Password));
        Assert.Throws<AppValidationException>(() => BackupEncryption.Decrypt(sealedFile, output, null));
    }

    [Fact]
    public void The_same_file_encrypts_differently_each_time()
    {
        var plain = Write("plain.bin", RandomData(1000));
        BackupEncryption.Encrypt(plain, Path.Combine(_folder, "a.bin"), Password);
        BackupEncryption.Encrypt(plain, Path.Combine(_folder, "b.bin"), Password);
        Assert.NotEqual(File.ReadAllBytes(Path.Combine(_folder, "a.bin")), File.ReadAllBytes(Path.Combine(_folder, "b.bin")));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("1234567", false)]
    [InlineData("12345678", true)]
    public void A_backup_password_needs_eight_characters(string? password, bool accepted) =>
        Assert.Equal(accepted, BackupEncryption.CheckPassword(password) is null);

    private static BackupManifest Manifest() => new(BackupArchive.FormatVersion, "Apex SolePOS", "1.0.0", new DateTime(2026, 12, 13, 5, 0, 0, DateTimeKind.Utc),
        "Manual", "Sqlite", BackupArchive.SqliteEntry, ["20260101000000_Initial"],
        new BackupContents("D House of Super Steps", 1, 0, 0, 0, null, 0, 0, 0, 0), "SHOP-PC", []);

    [Theory]
    [InlineData(null)]
    [InlineData(Password)]
    public async Task A_package_holds_the_database_and_support_files_and_checks_them(string? password)
    {
        var database = Write("live.db", RandomData(200_000));
        var settings = Write("appsettings.json", "{ \"Regional\": {} }"u8.ToArray());
        var package = Path.Combine(_folder, "ApexSolePOS-backup-20261213-100000.apexbak");

        var hash = await BackupArchive.WriteAsync(package, Manifest(), database, [("appsettings.json", settings)], password, Ct);

        Assert.Equal(await BackupArchive.HashAsync(package, Ct), hash);
        Assert.False(File.Exists(package + ".partial"));
        Assert.Equal(password is null ? BackupFileFormat.Package : BackupFileFormat.EncryptedPackage, BackupArchive.Detect(package));
        var opened = await BackupArchive.OpenAsync(package, password, Path.Combine(_folder, "open"), Ct);
        Assert.Equal(File.ReadAllBytes(database), File.ReadAllBytes(opened.DatabaseFile));
        Assert.Equal("SHOP-PC", opened.Manifest!.ComputerName);
        Assert.Contains(opened.Manifest.Files, f => f.Name == BackupArchive.SupportFolder + "appsettings.json");
        Assert.All(opened.Manifest.Files, f => Assert.Equal(64, f.Sha256.Length));
    }

    [Fact]
    public async Task Files_that_are_not_backups_are_refused()
    {
        var text = Write("notes.apexbak", "hello"u8.ToArray());
        Assert.Equal(BackupFileFormat.Unknown, BackupArchive.Detect(text));
        await Assert.ThrowsAsync<AppValidationException>(() => BackupArchive.OpenAsync(text, null, Path.Combine(_folder, "open"), Ct));
    }

    // ------------------------------------------------------------------ schedule

    private static BackupSettings Settings(BackupSchedule schedule) => new(@"E:\Backups", schedule, new TimeOnly(21, 0), 30)
    {
        Weekday = DayOfWeek.Friday,
        MonthDay = 15,
    };

    [Theory]
    [InlineData("2026-12-13 20:59", "2026-12-12 21:00")] // Sunday before the time: Saturday's
    [InlineData("2026-12-13 21:00", "2026-12-13 21:00")]
    public void Daily_backups_are_due_at_the_time_each_day(string now, string expected) =>
        Assert.Equal(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            BackupPlanner.MostRecentScheduledTime(DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture), Settings(BackupSchedule.Daily)));

    [Theory]
    [InlineData("2026-12-13 10:00", "2026-12-11 21:00", "2026-12-18 21:00")] // Sunday: last Friday, next Friday
    [InlineData("2026-12-18 20:00", "2026-12-11 21:00", "2026-12-18 21:00")] // Friday before the time
    [InlineData("2026-12-18 21:30", "2026-12-18 21:00", "2026-12-25 21:00")]
    public void Weekly_backups_are_due_on_their_weekday(string now, string last, string next)
    {
        var at = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(DateTime.Parse(last, System.Globalization.CultureInfo.InvariantCulture), BackupPlanner.MostRecentScheduledTime(at, Settings(BackupSchedule.Weekly)));
        Assert.Equal(DateTime.Parse(next, System.Globalization.CultureInfo.InvariantCulture), BackupPlanner.NextScheduledTime(at, Settings(BackupSchedule.Weekly)));
    }

    [Theory]
    [InlineData("2026-12-13 10:00", "2026-11-15 21:00", "2026-12-15 21:00")]
    [InlineData("2026-12-15 21:00", "2026-12-15 21:00", "2027-01-15 21:00")]
    [InlineData("2027-01-02 09:00", "2026-12-15 21:00", "2027-01-15 21:00")] // across the year end
    public void Monthly_backups_are_due_on_their_day(string now, string last, string next)
    {
        var at = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(DateTime.Parse(last, System.Globalization.CultureInfo.InvariantCulture), BackupPlanner.MostRecentScheduledTime(at, Settings(BackupSchedule.Monthly)));
        Assert.Equal(DateTime.Parse(next, System.Globalization.CultureInfo.InvariantCulture), BackupPlanner.NextScheduledTime(at, Settings(BackupSchedule.Monthly)));
    }

    [Fact]
    public void A_missed_backup_is_due_once_and_off_is_never_due()
    {
        var now = new DateTime(2026, 12, 20, 9, 0, 0);
        Assert.True(BackupPlanner.IsDue(now, Settings(BackupSchedule.Weekly), new DateTime(2026, 12, 10, 21, 0, 0)));
        Assert.False(BackupPlanner.IsDue(now, Settings(BackupSchedule.Weekly), new DateTime(2026, 12, 18, 21, 0, 0)));
        Assert.False(BackupPlanner.IsDue(now, Settings(BackupSchedule.Off), DateTime.MinValue));
    }

    // ------------------------------------------------------------------ settings rules

    [Fact]
    public void Copies_must_be_full_distinct_folders_and_at_most_four()
    {
        var settings = Settings(BackupSchedule.Daily);
        Assert.Null((settings with { Copies = [new(@"F:\Copies", BackupTargetKind.UsbDrive), new(@"\\OFFICE\Backups", BackupTargetKind.NetworkFolder)] }).Check());
        Assert.NotNull((settings with { Copies = [new("Copies", BackupTargetKind.UsbDrive)] }).Check());
        Assert.NotNull((settings with { Copies = [new(@"E:\Backups\", BackupTargetKind.UsbDrive)] }).Check()); // the backup folder itself
        Assert.NotNull((settings with { Copies = [new(@"F:\A", BackupTargetKind.UsbDrive), new(@"f:\a", BackupTargetKind.CloudFolder)] }).Check());
        Assert.NotNull((settings with { Copies = [.. Enumerable.Range(1, 5).Select(i => new BackupTarget($@"F:\C{i}", BackupTargetKind.UsbDrive))] }).Check());
        Assert.NotNull((settings with { MonthDay = 29 }).Check());
    }

    [Fact]
    public void Settings_with_the_same_copies_are_equal()
    {
        var a = Settings(BackupSchedule.Daily) with { Copies = [new(@"F:\A", BackupTargetKind.UsbDrive)] };
        var b = Settings(BackupSchedule.Daily) with { Copies = [new(@"F:\A", BackupTargetKind.UsbDrive)] };
        Assert.Equal(a, b);
        Assert.NotEqual(a, b with { OnClose = true });
        Assert.NotEqual(a, b with { Copies = [] });
    }

    [Fact]
    public void Backup_file_names_are_recognised_exactly()
    {
        Assert.True(BackupService.IsBackupFileName("ApexSolePOS-backup-20261213-210000.apexbak"));
        Assert.True(BackupService.IsBackupFileName("ApexSolePOS-backup-20261213-210000-2.apexbak"));
        Assert.True(BackupService.IsBackupFileName("ApexSolePOS-backup-20261213-210000.db"));
        Assert.False(BackupService.IsBackupFileName("ApexSolePOS-backup-20261213-210000.apexbak.sha256"));
        Assert.False(BackupService.IsBackupFileName("ApexSolePOS-backup-latest.apexbak"));
    }

    [Fact]
    public void The_windows_task_starts_the_program_without_a_window_and_normal_rights()
    {
        var args = ScheduledBackupTask.CreateArguments(@"C:\Program Files\Apex SolePOS\Apex.SolePOS.Desktop.exe", new TimeOnly(21, 30));
        Assert.Equal(
            ["/Create", "/F", "/TN", @"Apex SolePOS\Backup while closed", "/SC", "DAILY", "/ST", "21:30",
             "/TR", "\"C:\\Program Files\\Apex SolePOS\\Apex.SolePOS.Desktop.exe\" --scheduled-backup", "/RL", "LIMITED"], args);
        Assert.Equal(["/Delete", "/F", "/TN", ScheduledBackupTask.TaskName], ScheduledBackupTask.DeleteArguments());
    }

    [Fact]
    public void Every_recovery_situation_has_steps()
    {
        Assert.Equal(5, RecoveryGuide.Scenarios.Count);
        Assert.All(RecoveryGuide.Scenarios, s => Assert.True(s.Steps.Count >= 3, s.Title));
    }
}
