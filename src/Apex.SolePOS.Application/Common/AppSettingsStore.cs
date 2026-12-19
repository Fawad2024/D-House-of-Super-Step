using System.Globalization;
using Apex.SolePOS.Application.Abstractions;
using Apex.SolePOS.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace Apex.SolePOS.Application.Common;

/// <summary>Reads and writes key/value rows of the AppSettings table inside the caller's unit of work.</summary>
internal static class AppSettingsStore
{
    public static async Task<Dictionary<string, string>> ReadAsync(IAppDbContext db, IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        var wanted = keys.ToList();
        return await db.AppSettings.AsNoTracking()
            .Where(s => wanted.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.Ordinal, cancellationToken);
    }

    public static async Task WriteAsync(IAppDbContext db, string key, string? value, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var setting = await db.AppSettings.SingleOrDefaultAsync(s => s.Key == key, cancellationToken)
                      ?? db.AppSettings.Local.SingleOrDefault(s => s.Key == key);
        var text = value ?? string.Empty;
        if (setting is null)
        {
            db.AppSettings.Add(new AppSetting(key, text, nowUtc));
        }
        else if (setting.Value != text)
        {
            setting.SetValue(text, nowUtc);
        }
    }

    public static string Format(bool value) => value ? "true" : "false";

    public static string Format(DateTime utc) => utc.ToString("O", CultureInfo.InvariantCulture);

    public static bool ParseBool(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var raw) && string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);

    public static string? ParseText(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw) ? raw : null;

    public static DateTime? ParseUtc(IReadOnlyDictionary<string, string> values, string key) =>
        values.TryGetValue(key, out var raw) && DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;

    public static TEnum ParseEnum<TEnum>(IReadOnlyDictionary<string, string> values, string key, TEnum fallback)
        where TEnum : struct, Enum =>
        values.TryGetValue(key, out var raw) && Enum.TryParse<TEnum>(raw, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : fallback;
}
