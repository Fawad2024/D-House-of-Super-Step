using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Apex.SolePOS.Persistence.Conventions;

/// <summary>Helpers that state the meaning of a decimal column; the conventions turn that into storage rules.</summary>
public static class ModelExtensions
{
    /// <summary>Annotation set on decimal properties that may hold negative values (differences, adjustments).</summary>
    public const string SignedAnnotation = "Apex:Signed";

    /// <summary>A unit cost, price per piece before rounding, rate or percentage: 4 decimal places.</summary>
    public static PropertyBuilder<decimal> HasFourDecimals(this PropertyBuilder<decimal> property) => property.HasPrecision(18, 4);

    /// <inheritdoc cref="HasFourDecimals(PropertyBuilder{decimal})"/>
    public static PropertyBuilder<decimal?> HasFourDecimals(this PropertyBuilder<decimal?> property) => property.HasPrecision(18, 4);

    /// <summary>The value may be negative; by default every decimal column has a CHECK (value &gt;= 0).</summary>
    public static PropertyBuilder<decimal> AllowsNegative(this PropertyBuilder<decimal> property) => property.HasAnnotation(SignedAnnotation, true);

    /// <inheritdoc cref="AllowsNegative(PropertyBuilder{decimal})"/>
    public static PropertyBuilder<decimal?> AllowsNegative(this PropertyBuilder<decimal?> property) => property.HasAnnotation(SignedAnnotation, true);
}
