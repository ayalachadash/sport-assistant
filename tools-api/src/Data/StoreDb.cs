using Microsoft.EntityFrameworkCore;

namespace ToolsApi.Data;

public class StoreDb(DbContextOptions<StoreDb> options) : DbContext(options)
{
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Variant> Variants => Set<Variant>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Category>().HasIndex(c => c.Slug).IsUnique();

        model.Entity<Product>(p =>
        {
            p.HasIndex(x => x.Sku).IsUnique();
            p.HasIndex(x => new { x.CategoryId, x.Gender });
            p.Ignore(x => x.EffectivePrice);
            p.Property(x => x.Price).HasPrecision(10, 2);
            p.Property(x => x.SalePrice).HasPrecision(10, 2);
        });

        model.Entity<Variant>().HasIndex(v => new { v.ProductId, v.Color, v.Size }).IsUnique();

        // SQLite has no decimal type, so EF cannot compare or sort decimals there.
        // Locally we store prices as REAL; PostgreSQL (in the cloud) keeps numeric(10,2).
        if (Database.IsSqlite())
        {
            model.Entity<Product>().Property(x => x.Price).HasConversion<double>();
            model.Entity<Product>().Property(x => x.SalePrice).HasConversion<double?>();
        }
    }
}
