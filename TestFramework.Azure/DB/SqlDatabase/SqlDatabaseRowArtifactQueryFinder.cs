using TestFramework.Core.Steps;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TestFramework.Azure.Identifier;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Steps.Options;
using TestFramework.Core.Logging;
using TestFramework.Core.Variables;

namespace TestFramework.Azure.DB.SqlDatabase;

/// <summary>
/// Finds SQL row artifacts by executing an EF Core query.
/// </summary>
/// <typeparam name="TRow">The row entity type returned by the query.</typeparam>
public class SqlDatabaseRowArtifactQueryFinder<TRow>
    : ArtifactFinder<SqlDatabaseRowArtifactDescriber<TRow>, SqlDatabaseRowArtifactData<TRow>, SqlDatabaseRowArtifactReference<TRow>>
    where TRow : class
{
    private readonly SqlDatabaseIdentifier dbIdentifier;
    private readonly VariableReference<Func<IQueryable<TRow>, IQueryable<TRow>>> query;

    /// <summary>
    /// Initializes a finder from a fixed query.
    /// </summary>
    /// <param name="identifier">The SQL database identifier.</param>
    /// <param name="queryModifier">A delegate that shapes the query before execution.</param>
    public SqlDatabaseRowArtifactQueryFinder(SqlDatabaseIdentifier identifier, Func<IQueryable<TRow>, IQueryable<TRow>> queryModifier)
        : this(identifier, Var.Const(queryModifier))
    {
    }

    /// <summary>
    /// Initializes a finder from a query the run supplies, so it can be built from run values with <c>Transform</c>.
    /// </summary>
    /// <param name="identifier">The SQL database identifier.</param>
    /// <param name="query">The variable holding the delegate that shapes the query before execution.</param>
    public SqlDatabaseRowArtifactQueryFinder(SqlDatabaseIdentifier identifier, VariableReference<Func<IQueryable<TRow>, IQueryable<TRow>>> query)
    {
        dbIdentifier = identifier;
        this.query = query;
    }

    /// <summary>
    /// Finds the first matching SQL row.
    /// </summary>
    public override async Task<ArtifactFinderResult?> FindAsync(RunContext context)
    {
        ISqlDbContextResolver resolver = context.Services.GetRequiredService<ISqlDbContextResolver>();

        // Disposed here because Resolve creates a fresh context per call, and a context nobody
        // disposes holds its connection until the GC gets around to it.
        await using DbContext dbContext = resolver.Resolve(context, dbIdentifier);
        await resolver.EnsureReadyAsync(context, dbContext, dbIdentifier);

        TRow? entity = await query.GetRequiredValue(context.Variables)(dbContext.Set<TRow>()).FirstOrDefaultAsync(context.Deadline.Token);
        if (entity is null) return null;

        SqlDatabaseRowArtifactReference<TRow> reference = BuildReference(dbContext, entity);
        return new ArtifactFinderResult(reference);
    }

    /// <inheritdoc />
    public override void DeclareIO(StepIOContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        contract.Input(query);
    }

    /// <summary>
    /// Finds all matching SQL rows.
    /// </summary>
    public override async Task<ArtifactFinderResultMulti> FindMultiAsync(RunContext context)
    {
        ISqlDbContextResolver resolver = context.Services.GetRequiredService<ISqlDbContextResolver>();
        await using DbContext dbContext = resolver.Resolve(context, dbIdentifier);
        await resolver.EnsureReadyAsync(context, dbContext, dbIdentifier);

        List<TRow> entities = await query.GetRequiredValue(context.Variables)(dbContext.Set<TRow>()).ToListAsync(context.Deadline.Token);

        List<ArtifactFinderResult> results = entities
            .Select(entity => new ArtifactFinderResult(BuildReference(dbContext, entity)))
            .ToList();

        return new ArtifactFinderResultMulti(results.ToArray());
    }

    private SqlDatabaseRowArtifactReference<TRow> BuildReference(DbContext dbContext, TRow entity)
    {
        string[] pkStringValues = SqlDatabaseRowArtifactReference<TRow>.KeyValuesOf(dbContext, entity);
        VariableReference<string>[] pkRefs = pkStringValues.Select(v => Var.Const(v)).ToArray();

        SqlDatabaseRowArtifactReference<TRow> reference = new SqlDatabaseRowArtifactReference<TRow>(dbIdentifier, pkRefs);
        // Pre-pin with already-resolved values so reference is immediately usable for cleanup
        reference.PinWithValues(pkStringValues);
        return reference;
    }
}
