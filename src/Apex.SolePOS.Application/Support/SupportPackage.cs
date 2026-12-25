using System.Globalization;
using System.IO.Compression;
using System.Text;
using Apex.SolePOS.Application.Common;

namespace Apex.SolePOS.Application.Support;

/// <summary>One device or part of this computer and how it is ("Receipt printer": "Ready").</summary>
/// <param name="NeedsAttention">True when something is set up but does not work.</param>
public sealed record DeviceState(string Name, string State, bool NeedsAttention = false);

/// <summary>This computer: Windows, memory, free space and devices. No computer, user or network names.</summary>
public sealed record ComputerDiagnostics(string ProgramVersion, string Mode, string Windows, string Runtime, long MemoryBytes, long? FreeDiskBytes,
    IReadOnlyList<DeviceState> Devices);

/// <summary>
/// The file a shop can give to software support: one text report and the support log. It is only ever saved where the
/// person chooses; the program never sends it.
/// </summary>
public static class SupportPackage
{
    public const string Extension = ".zip";
    public const string ReportEntry = "diagnostics.txt";
    public const int MaxLogFiles = 14;
    private const long MaxLogBytes = 2 * 1024 * 1024;

    public static string FileName(DateTime local) => $"ApexSolePOS-support-{local.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}{Extension}";

    /// <summary>The report, exactly as the person sees it before saving.</summary>
    public static string Report(SystemDiagnostics? system, ComputerDiagnostics computer, DisplayTimeZone timeZone)
    {
        ArgumentNullException.ThrowIfNull(computer);
        ArgumentNullException.ThrowIfNull(timeZone);
        var text = new StringBuilder();
        text.AppendLine($"{ProductInfo.EngineName} support diagnostics");
        text.AppendLine("Contains no passwords, customers, suppliers, staff names, sales or amounts.");
        text.AppendLine();
        text.AppendLine("PROGRAM");
        Line(text, "Version", computer.ProgramVersion);
        Line(text, "Works as", computer.Mode);
        if (system is null)
        {
            Line(text, "Database", "could not be read");
        }
        else
        {
            Line(text, "Prepared", timeZone.Format(system.CheckedAtUtc));
            Line(text, "Licence", system.LicenseStatus);
            text.AppendLine();
            text.AppendLine("DATABASE");
            Line(text, "Status", DatabaseText(system));
            Line(text, "Type", system.DatabaseProvider);
            Line(text, "Size", SizeText(system.DatabaseSizeBytes));
            Line(text, "Schema", $"{system.MigrationsInstalled} steps, latest {system.LatestMigration ?? "none"}");
            if (system.ProgramVersion != computer.ProgramVersion)
            {
                Line(text, "Server version", system.ProgramVersion);
            }

            text.AppendLine();
            text.AppendLine("BACKUP");
            Line(text, "Last backup", system.LastBackupUtc is { } last ? timeZone.Format(last) : "never");
            Line(text, "Last attempt", system.LastBackupAttemptFailed ? "FAILED" : "in order");
            Line(text, "Next automatic", system.NextAutomaticBackupUtc is { } next ? timeZone.Format(next) : "not set up");
        }

        text.AppendLine();
        text.AppendLine("COMPUTER");
        Line(text, "Windows", computer.Windows);
        Line(text, "Runtime", computer.Runtime);
        Line(text, "Memory", SizeText(computer.MemoryBytes));
        Line(text, "Free disk space", SizeText(computer.FreeDiskBytes));
        text.AppendLine();
        text.AppendLine("HARDWARE");
        foreach (var device in computer.Devices)
        {
            Line(text, device.Name, device.State);
        }

        return text.ToString();
    }

    public static string DatabaseText(SystemDiagnostics system)
    {
        ArgumentNullException.ThrowIfNull(system);
        return system.DatabaseProblem is not null ? "PROBLEM FOUND: " + SupportRedactor.Redact(system.DatabaseProblem)
            : system.DatabaseChecked ? "Connected, integrity check passed"
            : "Connected";
    }

    public static string SizeText(long? bytes) => bytes switch
    {
        null => "not known",
        >= 1024L * 1024 * 1024 => (bytes.Value / (1024m * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
        >= 1024 * 1024 => (bytes.Value / (1024m * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes.Value / 1024m).ToString("0", CultureInfo.InvariantCulture) + " KB",
    };

    /// <summary>The support log files that go into a package, newest first. Never the full log files.</summary>
    public static IReadOnlyList<string> LogFiles(string logsFolder) => !Directory.Exists(logsFolder)
        ? []
        : [.. Directory.EnumerateFiles(logsFolder, SupportLog.FilePrefix + "*.log").OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase).Take(MaxLogFiles)];

    /// <summary>Writes the package. Every log line is redacted once more on the way in.</summary>
    public static async Task WriteAsync(string path, string report, IReadOnlyList<string> logFiles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(logFiles);
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        await using (var writer = new StreamWriter(await zip.CreateEntry(ReportEntry).OpenAsync(cancellationToken), new UTF8Encoding(false)))
        {
            await writer.WriteAsync(report.AsMemory(), cancellationToken);
        }

        foreach (var file in logFiles)
        {
            // The program is still writing today's file.
            await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (source.Length > MaxLogBytes)
            {
                source.Seek(-MaxLogBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(source, Encoding.UTF8);
            await using var entry = new StreamWriter(await zip.CreateEntry("logs/" + Path.GetFileName(file)).OpenAsync(cancellationToken), new UTF8Encoding(false));
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                await entry.WriteLineAsync(SupportLog.Clean(line).AsMemory(), cancellationToken);
            }
        }
    }

    private static void Line(StringBuilder text, string name, string value) => text.AppendLine($"  {name + ":",-18}{value}");
}

/// <summary>
/// The support log: warnings and errors only, written beside the full log. Each entry holds the time, the part of the
/// program, the fixed wording of the message (never the values put into it) and the error's type and place in the code.
/// </summary>
public static class SupportLog
{
    public const string FilePrefix = "support-";
    private const int StampLength = 20; // 2026-12-24T09:15:02Z

    /// <summary>One entry. <paramref name="template"/> is the message as written in the code, with its {Placeholders}.</summary>
    public static string Entry(DateTimeOffset time, string level, string? source, string template, Exception? exception)
    {
        ArgumentNullException.ThrowIfNull(template);
        var text = new StringBuilder();
        text.Append(time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append(' ').Append(level).Append(' ')
            .Append(source ?? "Program").Append(": ").AppendLine(SupportRedactor.Redact(template.ReplaceLineEndings(" ")));
        for (var current = exception; current is not null; current = current.InnerException)
        {
            text.Append("  ").Append(current == exception ? string.Empty : "caused by ").Append(current.GetType().FullName);
            // Messages of the shop's own rules can name customers, articles or amounts: only the type is kept.
            if (current.GetType().Namespace?.StartsWith("Apex.", StringComparison.Ordinal) != true)
            {
                text.Append(": ").Append(SupportRedactor.Redact(current.Message.ReplaceLineEndings(" ")));
            }

            text.AppendLine();
            foreach (var frame in (current.StackTrace ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // "at Type.Method(…) in C:\folder\File.cs:line 12": the folder is not needed.
                var at = frame.IndexOf(" in ", StringComparison.Ordinal);
                text.Append("    ").AppendLine(at < 0 ? frame : frame[..at] + " in " + frame[(frame.LastIndexOf('\\') + 1)..]);
            }
        }

        return text.ToString();
    }

    /// <summary>Redacts a stored line again, keeping its time stamp readable.</summary>
    public static string Clean(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var stamped = line.Length > StampLength && line[4] == '-' && line[10] == 'T' && line[StampLength - 1] == 'Z';
        return stamped ? line[..StampLength] + SupportRedactor.Redact(line[StampLength..]) : SupportRedactor.Redact(line);
    }
}
