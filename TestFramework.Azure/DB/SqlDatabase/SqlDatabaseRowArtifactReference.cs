using TestFramework.Core.Steps;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TestFramework.Azure.Identifier;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Logging;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.DB.SqlDatabase;

/// <summary>
/// Reference to a SQL row addressed by its primary key values.
/// </summary>
/// <typeparam name="TRow">The row entity type.</typeparam>
public class SqlDatabaseRowArtifactReference<TRow> : ArtifactReference<SqlDatabaseRowArtifactReference<TRow>, SqlDatabaseRowArtifactDescriber<TRow>, SqlDatabaseRowArtifactData<TRow>>
    where TRow : class
{
    private readonly VariableReference<string>[] _primaryKeyValues;
    private string[] _pinnedPKValues = [];

    /// <summary>
    /// Whether the key comes from the seeded row rather than from the caller - known once the row is written, which
    /// also covers a key the database generates.
    /// </summary>
    internal bool DerivesKeys { get; }

    /// <summary>
    /// The SQL database identifier used to resolve the backing <c>DbContext</c>.
    /// </summary>
    public SqlDatabaseIdentifier DbIdentifier { get; }

    /// <summary>
    /// Initializes a SQL row artifact reference.
    /// </summary>
    /// <param name="dbIdentifier">The SQL database identifier.</param>
    /// <param name="primaryKeyValues">Primary key values in entity key order.</param>
    public SqlDatabaseRowArtifactReference(SqlDatabaseIdentifier dbIdentifier, params VariableReference<string>[] primaryKeyValues)
    {
        if (primaryKeyValues.Length == 0)
            throw new ArgumentException("At least one primary key value must be provided.", nameof(primaryKeyValues));

        DbIdentifier = dbIdentifier;
        _primaryKeyValues = primaryKeyValues;

        // A primary key is required above, so this reference can always address the row it deletes.
        // Whether it may delete it is the timeline's call, through MarkReadonly().
        CanDeconstruct = true;
    }

    /// <summary>
    /// Initializes a reference whose key is read from the row it seeds.
    /// </summary>
    /// <param name="dbIdentifier">The SQL database identifier.</param>
    internal SqlDatabaseRowArtifactReference(SqlDatabaseIdentifier dbIdentifier)
    {
        DbIdentifier = dbIdentifier;
        _primaryKeyValues = [];
        DerivesKeys = true;

        // The seed writes the row and learns its key in the same step, so cleanup can always address it.
        CanDeconstruct = true;
    }

    /// <summary>
    /// Pins the reference to concrete primary key values.
    /// </summary>
    public override void OnPinReference(RunContext context)
    {
        // A derived key is pinned by the seed that wrote the row; there are no variables to resolve.
        if (DerivesKeys) return;

        _pinnedPKValues = _primaryKeyValues
            .Select(v => v.GetRequiredValue(context.Variables))
            .ToArray();
    }

    /// <summary>
    /// Declares the variable inputs required by the reference.
    /// </summary>
    public override void DeclareIO(StepIOContract contract)
    {
        foreach (var pkRef in _primaryKeyValues)
            contract.Input(pkRef);
    }

    internal string[] GetPrimaryKeyValues(VariableStore variableStore)
    {
        if (DerivesKeys && _pinnedPKValues.Length == 0)
            throw new TestFramework.Core.Exceptions.FrameworkStateException(
                $"The key of the seeded '{typeof(TRow).Name}' row is read from the row when it is written, and it has not been written yet.");

        if (IsPinned || _pinnedPKValues.Length > 0) return _pinnedPKValues;
        return _primaryKeyValues.Select(v => v.GetRequiredValue(variableStore)).ToArray();
    }

    /// <summary>
    /// Pins this reference with pre-resolved PK string values.
    /// Used by <see cref="SqlDatabaseRowArtifactQueryFinder{TRow}"/> to create immediately-usable references
    /// without a live VariableStore (all PK values are known at query time).
    /// </summary>
    internal void PinWithValues(string[] values)
    {
        _pinnedPKValues = values;
    }

    /// <summary>
    /// A run-scoped copy; a derived key belongs to the run that wrote the row, so the copy starts without one.
    /// </summary>
    public override ArtifactReferenceGeneric CloneForRun()
    {
        SqlDatabaseRowArtifactReference<TRow> clone = (SqlDatabaseRowArtifactReference<TRow>)base.CloneForRun();
        if (DerivesKeys)
            clone._pinnedPKValues = [];

        return clone;
    }

    /// <summary>
    /// The row's primary key, in key order, as EF Core's model defines it.
    /// </summary>
    internal static object[] TypedKeyValuesOf(DbContext dbContext, TRow row) =>
        [.. KeyProperties(dbContext).Select(property => property.PropertyInfo?.GetValue(row)
            ?? throw new TestFramework.Core.Exceptions.FrameworkStateException($"Cannot read key property '{property.Name}' from entity '{typeof(TRow).Name}'."))];

    /// <summary>
    /// The row's primary key as the strings a reference is pinned with.
    /// </summary>
    internal static string[] KeyValuesOf(DbContext dbContext, TRow row) =>
        [.. TypedKeyValuesOf(dbContext, row).Select(value => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
            ?? throw new TestFramework.Core.Exceptions.FrameworkStateException($"A key property of '{typeof(TRow).Name}' returned null."))];

    private static IReadOnlyList<Microsoft.EntityFrameworkCore.Metadata.IProperty> KeyProperties(DbContext dbContext)
    {
        var entityType = dbContext.Model.FindEntityType(typeof(TRow))
            ?? throw new TestFramework.Core.Exceptions.FrameworkConfigurationException($"Entity type '{typeof(TRow).Name}' is not registered in the DbContext.");

        return entityType.FindPrimaryKey()?.Properties
            ?? throw new TestFramework.Core.Exceptions.FrameworkConfigurationException($"No primary key defined for entity '{typeof(TRow).Name}'.");
    }

    /// <summary>
    /// Resolves the reference into concrete artifact data.
    /// </summary>
    public override async Task<ArtifactResolveResult<SqlDatabaseRowArtifactDescriber<TRow>, SqlDatabaseRowArtifactData<TRow>, SqlDatabaseRowArtifactReference<TRow>>> ResolveToDataAsync(RunContext context, ArtifactVersionIdentifier versionIdentifier)
    {
        ISqlDbContextResolver resolver = context.Services.GetRequiredService<ISqlDbContextResolver>();
        await using DbContext dbContext = resolver.Resolve(context, DbIdentifier);
        await resolver.EnsureReadyAsync(context, dbContext, DbIdentifier);

        object[] keyValues = GetTypedKeyValues(dbContext, context.Variables);
        TRow? row = await dbContext.Set<TRow>().FindAsync(keyValues, context.Deadline.Token);

        if (row is null)
            return new ArtifactResolveResult<SqlDatabaseRowArtifactDescriber<TRow>, SqlDatabaseRowArtifactData<TRow>, SqlDatabaseRowArtifactReference<TRow>> { Found = false };

        return new ArtifactResolveResult<SqlDatabaseRowArtifactDescriber<TRow>, SqlDatabaseRowArtifactData<TRow>, SqlDatabaseRowArtifactReference<TRow>>
        {
            Found = true,
            Data = new SqlDatabaseRowArtifactData<TRow>(row) { Identifier = versionIdentifier }
        };
    }

    /// <summary>
    /// Converts string PK values to the types expected by EF Core's key definition.
    /// Validates that the provided count matches the EF Core composite key count.
    /// </summary>
    internal object[] GetTypedKeyValues(DbContext dbContext, VariableStore variableStore)
    {
        string[] rawValues = GetPrimaryKeyValues(variableStore);
        IReadOnlyList<Microsoft.EntityFrameworkCore.Metadata.IProperty> keyProperties = KeyProperties(dbContext);

        if (rawValues.Length != keyProperties.Count)
            throw new TestFramework.Core.Exceptions.FrameworkConfigurationException(
                $"Expected {keyProperties.Count} primary key value(s) for '{typeof(TRow).Name}' " +
                $"({string.Join(", ", keyProperties.Select(p => p.Name))}), " +
                $"but {rawValues.Length} were provided.");

        object[] keyValues = new object[rawValues.Length];
        for (int i = 0; i < rawValues.Length; i++)
        {
            Type clrType = keyProperties[i].ClrType;

            // Guid is not IConvertible, so Convert.ChangeType surfaced a raw InvalidCastException for
            // the most common non-primitive key type; anything else unconvertible refuses by name.
            try
            {
                keyValues[i] = clrType == typeof(Guid)
                    ? Guid.Parse(rawValues[i])
                    : Convert.ChangeType(rawValues[i], clrType);
            }
            catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
            {
                throw new TestFramework.Core.Exceptions.FrameworkConfigurationException(
                    $"The primary key value '{rawValues[i]}' for '{typeof(TRow).Name}.{keyProperties[i].Name}' cannot be read as {clrType.Name}.");
            }
        }
        return keyValues;
    }

    /// <summary>
    /// Returns a readable string representation of the reference.
    /// </summary>
    /// <returns>A string representation of the reference.</returns>
    public override string ToString() => (IsPinned || _pinnedPKValues.Length > 0)
        ? $"SQL Row<{typeof(TRow).Name}>: {DbIdentifier}/({string.Join(", ", _pinnedPKValues)})"
        : $"SQL Row<{typeof(TRow).Name}> (unresolved)";
}
