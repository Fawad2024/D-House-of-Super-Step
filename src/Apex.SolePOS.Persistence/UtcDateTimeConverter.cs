using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Apex.SolePOS.Persistence;

/// <summary>Writes DateTime values as UTC and marks values read from the database as UTC.</summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Utc ? v : v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : DateTime.SpecifyKind(v, DateTimeKind.Utc),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
