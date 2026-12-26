using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Application.Backups;

/// <summary>What a backup holds, in figures a person can check before restoring it.</summary>
public sealed record BackupContents(
    string? BusinessName,
    int Products,
    int ProductImages,
    int Customers,
    int Sales,
    DateTime? LastSaleUtc,
    int JournalEntries,
    long JournalDebitMinor,
    long JournalCreditMinor,
    int StockMovements);

/// <summary>One file inside a backup, with its size and SHA-256.</summary>
public sealed record BackupFileEntry(string Name, long Size, string Sha256);

/// <summary>
/// The description stored inside every backup (manifest.json): when and by which version it was made, the database
/// provider and the schema version (applied migrations), what it contains and the checksum of every file in it.
/// </summary>
public sealed record BackupManifest(
    int FormatVersion,
    string Product,
    string AppVersion,
    DateTime CreatedAtUtc,
    string Kind,
    string Provider,
    string DatabaseEntry,
    IReadOnlyList<string> Migrations,
    BackupContents Contents,
    string ComputerName,
    IReadOnlyList<BackupFileEntry> Files)
{
    public string? LatestMigration => Migrations.Count == 0 ? null : Migrations[^1];
}

/// <summary>The kinds of file a restore accepts.</summary>
public enum BackupFileFormat
{
    Unknown = 0,

    /// <summary>A backup package of this version (zip with manifest and checksums).</summary>
    Package = 1,

    /// <summary>A package protected with the backup password.</summary>
    EncryptedPackage = 2,

    /// <summary>A plain database copy made by earlier versions (ApexSolePOS-backup-….db).</summary>
    SqliteCopy = 3,
}

/// <summary>An opened backup: its manifest (none for an older plain copy) and the database file taken out of it.</summary>
public sealed record OpenedBackup(BackupFileFormat Format, BackupManifest? Manifest, string DatabaseFile, string DatabaseEntry);

/// <summary>
/// Writes and reads backup packages: a zip file (compressed) holding manifest.json, the database copy, a short
/// "how to restore" note and supporting files. Every file's SHA-256 is in the manifest and is checked when the
/// package is opened; the package can be encrypted as a whole (<see cref="BackupEncryption"/>).
/// </summary>
public static class BackupArchive
{
    public const string Extension = ".apexbak";
    public const string ChecksumExtension = ".sha256";
    public const int FormatVersion = 1;
    public const string ManifestEntry = "manifest.json";
    public const string SqliteEntry = "database/apexsolepos.db";
    public const string PostgreSqlEntry = "database/apexsolepos.pgdump";
    public const string ReadMeEntry = "HOW-TO-RESTORE.txt";
    public const string SupportFolder = "support/";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly byte[] SqliteHeader = "SQLite format 3\0"u8.ToArray();

    /// <summary>
    /// Writes the package to <paramref name="destination"/> (first under a temporary name, so a half-written file never
    /// carries the final name) and returns the SHA-256 of the finished file.
    /// </summary>
    public static async Task<string> WriteAsync(string destination, BackupManifest manifest, string databaseFile,
        IReadOnlyList<(string Entry, string Path)> supportFiles, string? password, CancellationToken cancellationToken)
    {
        var zipPath = destination + ".partial";
        var encryptedPath = destination + ".encrypting";
        try
        {
            var files = new List<BackupFileEntry>();
            await using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                files.Add(await AddFileAsync(zip, manifest.DatabaseEntry, databaseFile, cancellationToken));
                foreach (var (entry, path) in supportFiles.Where(f => File.Exists(f.Path)))
                {
                    files.Add(await AddFileAsync(zip, SupportFolder + entry, path, cancellationToken));
                }

                files.Add(await AddBytesAsync(zip, ReadMeEntry, Encoding.UTF8.GetBytes(ReadMe(manifest)), cancellationToken));
                var described = manifest with { Files = files };
                await AddBytesAsync(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(described, Json), cancellationToken);
            }

            if (password is null)
            {
                File.Move(zipPath, destination);
            }
            else
            {
                BackupEncryption.Encrypt(zipPath, encryptedPath, password);
                File.Delete(zipPath);
                File.Move(encryptedPath, destination);
            }

            return await HashAsync(destination, cancellationToken);
        }
        finally
        {
            File.Delete(zipPath);
            File.Delete(encryptedPath);
        }
    }

    /// <summary>What kind of file this is, from its first bytes.</summary>
    public static BackupFileFormat Detect(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> start = stackalloc byte[16];
        var read = stream.ReadAtLeast(start, 16, throwOnEndOfStream: false);
        if (read >= 8 && start[..8].SequenceEqual("APXENC01"u8))
        {
            return BackupFileFormat.EncryptedPackage;
        }

        if (read >= 4 && start[0] == (byte)'P' && start[1] == (byte)'K' && start[2] == 3 && start[3] == 4)
        {
            return BackupFileFormat.Package;
        }

        return read == 16 && start.SequenceEqual(SqliteHeader) ? BackupFileFormat.SqliteCopy : BackupFileFormat.Unknown;
    }

    /// <summary>
    /// Opens a backup into <paramref name="workFolder"/>: decrypts it if needed, reads the manifest, takes the database
    /// out and checks the SHA-256 of every file against the manifest. Anything wrong gives an
    /// <see cref="AppValidationException"/> in plain words.
    /// </summary>
    public static async Task<OpenedBackup> OpenAsync(string path, string? password, string workFolder, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new AppValidationException("The backup file cannot be found. Check that the USB drive or folder is connected.");
        }

        Directory.CreateDirectory(workFolder);
        var format = Detect(path);
        switch (format)
        {
            case BackupFileFormat.SqliteCopy:
            {
                var copy = Path.Combine(workFolder, "database.db");
                File.Copy(path, copy, overwrite: true);
                return new OpenedBackup(format, null, copy, SqliteEntry);
            }

            case BackupFileFormat.EncryptedPackage:
            {
                var zip = Path.Combine(workFolder, "package.zip");
                File.Delete(zip);
                BackupEncryption.Decrypt(path, zip, password);
                return await ReadPackageAsync(zip, format, workFolder, cancellationToken);
            }

            case BackupFileFormat.Package:
                return await ReadPackageAsync(path, format, workFolder, cancellationToken);

            default:
                throw new AppValidationException("This file is not a backup made by this program.");
        }
    }

    public static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    /// <summary>The line of a .sha256 file next to a backup, in the format of sha256sum ("hash  name").</summary>
    public static string ChecksumLine(string sha256, string fileName) => $"{sha256}  {fileName}";

    private static async Task<OpenedBackup> ReadPackageAsync(string zipPath, BackupFileFormat format, string workFolder, CancellationToken cancellationToken)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var manifestEntry = zip.GetEntry(ManifestEntry) ?? throw new AppValidationException("This file is not a backup made by this program.");
            BackupManifest manifest;
            await using (var stream = manifestEntry.Open())
            {
                manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(stream, Json, cancellationToken)
                           ?? throw new AppValidationException("The description inside the backup cannot be read.");
            }

            if (manifest.FormatVersion > FormatVersion)
            {
                throw new AppValidationException("This backup was made by a newer version of the program. Install that version first.");
            }

            if (manifest.Files is null || manifest.Files.All(f => f.Name != manifest.DatabaseEntry))
            {
                throw new AppValidationException("The backup does not contain the shop's database.");
            }

            string? database = null;
            foreach (var expected in manifest.Files)
            {
                var entry = zip.GetEntry(expected.Name) ?? throw new AppValidationException($"The backup is incomplete: {expected.Name} is missing.");
                var target = expected.Name == manifest.DatabaseEntry ? Path.Combine(workFolder, Path.GetFileName(expected.Name)) : null;
                var actual = await HashEntryAsync(entry, target, cancellationToken);
                if (!string.Equals(actual, expected.Sha256, StringComparison.OrdinalIgnoreCase) || entry.Length != expected.Size)
                {
                    throw new AppValidationException($"The backup is damaged: {expected.Name} does not match its checksum. Try another backup copy.");
                }

                database ??= target;
            }

            return new OpenedBackup(format, manifest, database!, manifest.DatabaseEntry);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or NotSupportedException)
        {
            throw new AppValidationException("The backup file is damaged and cannot be opened. Try another backup copy.");
        }
    }

    private static async Task<string> HashEntryAsync(ZipArchiveEntry entry, string? extractTo, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = entry.Open();
        await using var target = extractTo is null ? null : new FileStream(extractTo, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1 << 16];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            if (target is not null)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static async Task<BackupFileEntry> AddFileAsync(ZipArchive zip, string name, string path, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        await using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        await using (var target = entry.Open())
        {
            var buffer = new byte[1 << 16];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                size += read;
            }
        }

        return new BackupFileEntry(name, size, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static async Task<BackupFileEntry> AddBytesAsync(ZipArchive zip, string name, byte[] data, CancellationToken cancellationToken)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using (var target = entry.Open())
        {
            await target.WriteAsync(data, cancellationToken);
        }

        return new BackupFileEntry(name, data.Length, Convert.ToHexStringLower(SHA256.HashData(data)));
    }

    private static string ReadMe(BackupManifest manifest) => $"""
        {ProductInfo.EngineName} backup
        Made: {manifest.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC on {manifest.ComputerName}, program version {manifest.AppVersion}.
        Business: {manifest.Contents.BusinessName}

        To restore: install the program, sign in as the owner or an administrator, open Backup and Restore,
        choose "Restore from a backup" and pick this file. Do not unpack it yourself.

        Support: WhatsApp {ProductInfo.DeveloperWhatsApp}

        """ + string.Join(Environment.NewLine, RecoveryGuide.Scenarios.Select(s =>
            s.Title + Environment.NewLine + string.Join(Environment.NewLine, s.Steps.Select((step, i) => $"  {i + 1}. {step}")) + Environment.NewLine));
}
