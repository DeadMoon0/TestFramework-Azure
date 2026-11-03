using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestFramework.Azure.DB.SqlDatabase;
using TestFramework.Azure.Identifier;
using TestFramework.Core.Artifacts;
using TestFramework.Core.Exceptions;
using TestFramework.Core.Steps;

namespace TestFramework.Azure.Tests;

/// <summary>
/// A seeded SQL row carries its own key, so seeding takes the row and nothing else - and a key the database
/// generates is the one the row is read back and cleaned up by.
/// </summary>
public class SqlSeedingTests
{
    [Fact]
    public async Task A_seeded_row_whose_key_the_database_generates_is_cleaned_up_by_that_key()
    {
        Shop shop = new();
        SqlDatabaseRowArtifactReference<Order> reference = new("shop");

        await new SqlDatabaseRowArtifactDescriber<Order>().Setup(shop.Context, new SqlDatabaseRowArtifactData<Order>(new Order { Name = "first" }), reference);
        int generated = shop.Read(db => db.Orders.Single().Id);
        await new SqlDatabaseRowArtifactDescriber<Order>().Deconstruct(shop.Context, reference);

        Assert.NotEqual(0, generated);
        Assert.Equal(0, shop.Read(db => db.Orders.Count()));
    }

    [Fact]
    public async Task One_seeded_row_handed_to_two_runs_is_inserted_by_each_and_stays_as_declared()
    {
        // A reused timeline or artifact set hands the same row object to every run.
        Order declared = new() { Name = "shared" };
        Shop first = new();
        Shop second = new();

        await new SqlDatabaseRowArtifactDescriber<Order>().Setup(first.Context, new SqlDatabaseRowArtifactData<Order>(declared), new SqlDatabaseRowArtifactReference<Order>("shop"));
        await new SqlDatabaseRowArtifactDescriber<Order>().Setup(second.Context, new SqlDatabaseRowArtifactData<Order>(declared), new SqlDatabaseRowArtifactReference<Order>("shop"));

        Assert.Equal(0, declared.Id);
        Assert.Equal(["shared"], first.Read(db => db.Orders.Select(order => order.Name).ToArray()));
        Assert.Equal(["shared"], second.Read(db => db.Orders.Select(order => order.Name).ToArray()));
    }

    [Fact]
    public async Task A_seeded_row_is_inserted_with_the_rows_it_carries_and_they_too_stay_as_declared()
    {
        Order declared = new() { Name = "with-lines", Lines = [new OrderLine { Sku = "a" }, new OrderLine { Sku = "b" }] };
        Shop first = new();
        Shop second = new();

        await new SqlDatabaseRowArtifactDescriber<Order>().Setup(first.Context, new SqlDatabaseRowArtifactData<Order>(declared), new SqlDatabaseRowArtifactReference<Order>("shop"));
        await new SqlDatabaseRowArtifactDescriber<Order>().Setup(second.Context, new SqlDatabaseRowArtifactData<Order>(declared), new SqlDatabaseRowArtifactReference<Order>("shop"));

        Assert.Equal(["a", "b"], first.Read(db => db.Lines.Select(line => line.Sku).AsEnumerable().Order().ToArray()));
        Assert.Equal(["a", "b"], second.Read(db => db.Lines.Select(line => line.Sku).AsEnumerable().Order().ToArray()));
        Assert.Equal(0, declared.Id);
        Assert.All(declared.Lines, line => Assert.Equal(0, line.Id));
    }

    [Fact]
    public async Task A_seeded_row_that_already_exists_is_updated_in_place()
    {
        Shop shop = new();
        shop.Write(db => db.Tags.Add(new Tag { Code = "eu", Label = "old" }));

        await new SqlDatabaseRowArtifactDescriber<Tag>().Setup(shop.Context, new SqlDatabaseRowArtifactData<Tag>(new Tag { Code = "eu", Label = "new" }), new SqlDatabaseRowArtifactReference<Tag>("shop"));

        Assert.Equal(["new"], shop.Read(db => db.Tags.Select(tag => tag.Label).ToArray()));
    }

    [Fact]
    public async Task A_seeded_row_cannot_be_read_back_before_it_is_written()
    {
        Shop shop = new();

        await Assert.ThrowsAsync<FrameworkStateException>(() =>
            new SqlDatabaseRowArtifactReference<Order>("shop").ResolveToDataAsync(shop.Context, ArtifactVersionIdentifier.Default));
    }

    private sealed class Shop
    {
        private readonly DbContextOptions<ShopContext> options = new DbContextOptionsBuilder<ShopContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

        public Shop()
        {
            ServiceCollection services = new();
            services.AddSingleton<ISqlDbContextResolver>(new Resolver(options));
            Context = RunContext.Detached(services.BuildServiceProvider());
        }

        public RunContext Context { get; }

        public T Read<T>(Func<ShopContext, T> read)
        {
            using ShopContext db = new(options);
            return read(db);
        }

        public void Write(Action<ShopContext> write)
        {
            using ShopContext db = new(options);
            write(db);
            db.SaveChanges();
        }
    }

    private sealed class Resolver(DbContextOptions<ShopContext> options) : ISqlDbContextResolver
    {
        public DbContext Resolve(RunContext context, SqlDatabaseIdentifier identifier) => new ShopContext(options);

        public Task EnsureReadyAsync(RunContext context, DbContext dbContext, SqlDatabaseIdentifier identifier) => Task.CompletedTask;
    }

    private sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        public DbSet<Tag> Tags => Set<Tag>();

        public DbSet<OrderLine> Lines => Set<OrderLine>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Order>().HasKey(order => order.Id);
            modelBuilder.Entity<Order>().Property(order => order.Id).ValueGeneratedOnAdd();
            modelBuilder.Entity<Tag>().HasKey(tag => tag.Code);
            modelBuilder.Entity<OrderLine>().HasKey(line => line.Id);
            modelBuilder.Entity<OrderLine>().Property(line => line.Id).ValueGeneratedOnAdd();
            modelBuilder.Entity<Order>().HasMany(order => order.Lines).WithOne().HasForeignKey(line => line.OrderId);
        }
    }

    public sealed class Order
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";

        public List<OrderLine> Lines { get; set; } = [];
    }

    public sealed class OrderLine
    {
        public int Id { get; set; }

        public int OrderId { get; set; }

        public string Sku { get; set; } = "";
    }

    public sealed class Tag
    {
        public string Code { get; set; } = "";

        public string Label { get; set; } = "";
    }
}
