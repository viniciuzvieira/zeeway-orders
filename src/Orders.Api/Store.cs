using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace Orders.Api;

public sealed class ChargeIntent
{
    public Guid OrderId { get; init; }
    public required string CorrelationId { get; init; }
    public DateTimeOffset NextAttempt { get; set; } = DateTimeOffset.UtcNow;
    public int Attempts { get; set; }
    public bool Completed { get; set; }
}
public sealed class Receipt
{
    public Guid EventId { get; init; }
    public Guid OrderId { get; init; }
    public required string Type { get; init; }
    public long Sequence { get; init; }
}

public sealed class OutboxMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid OrderId { get; init; }
    public required string Type { get; init; }
    public required string CorrelationId { get; init; }
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? PublishedAt { get; set; }
}

public sealed class Store(DbContextOptions<Store> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<ChargeIntent> Charges => Set<ChargeIntent>();
    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var orders = model.Entity<Order>();
        orders.HasIndex(o => o.IdempotencyKey).IsUnique().HasDatabaseName("uq_order_key");
        orders.HasIndex(o => new { o.Status, o.CreatedAt, o.Id });
        orders.Property(o => o.Status).HasConversion<string>();
        orders.Property(o => o.Version).IsConcurrencyToken();
        orders.Property(o => o.ItemsJson).HasColumnType("jsonb");
        model.Entity<ChargeIntent>().HasKey(c => c.OrderId);
        model.Entity<ChargeIntent>().HasOne<Order>().WithOne().HasForeignKey<ChargeIntent>(c => c.OrderId);
        model.Entity<ChargeIntent>().HasIndex(c => new { c.Completed, c.NextAttempt });
        model.Entity<Receipt>().HasKey(r => r.EventId).HasName("pk_receipt");
        model.Entity<OutboxMessage>().HasIndex(m => new { m.OrderId, m.Type }).IsUnique();
        model.Entity<OutboxMessage>().HasIndex(m => m.OccurredAt).HasFilter("\"PublishedAt\" IS NULL");
    }

    public static bool IsDuplicate(DbUpdateException ex, string constraint) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg &&
        pg.ConstraintName == constraint;
}

public sealed class DesignTimeStore : IDesignTimeDbContextFactory<Store>
{
    public Store CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<Store>().UseNpgsql("Host=localhost;Database=orders").Options);
}
