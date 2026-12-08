using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace ToolsApi.Data;

/// <summary>
/// Loads catalog.json into an empty database. The JSON file is the source of truth for the demo catalog;
/// stock per color/size defaults to 6, with "lowStock" entries set to 2 and "outOfStock" entries to 0.
/// </summary>
public static class CatalogSeeder
{
    public const int DefaultStock = 6;
    public const int LowStock = 2;

    public static async Task SeedAsync(StoreDb db, string catalogPath, CancellationToken ct = default)
    {
        if (await db.Products.AnyAsync(ct)) return;

        var json = await File.ReadAllTextAsync(catalogPath, ct);
        var catalog = JsonSerializer.Deserialize<CatalogFile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException($"Catalog file {catalogPath} is empty");

        var categories = catalog.Categories.ToDictionary(
            c => c.Slug,
            c => new Category { Slug = c.Slug, Name = c.Name, Keywords = string.Join('|', c.Keywords) });
        db.Categories.AddRange(categories.Values);

        foreach (var p in catalog.Products)
        {
            if (!categories.TryGetValue(p.Category, out var category))
                throw new InvalidOperationException($"Product {p.Sku} has unknown category '{p.Category}'");

            var product = new Product
            {
                Sku = p.Sku, Name = p.Name, Brand = p.Brand, Category = category, Gender = p.Gender,
                Price = p.Price, SalePrice = p.SalePrice, Description = p.Description,
            };
            foreach (var color in p.Colors)
            foreach (var size in p.Sizes)
            {
                var key = $"{color}/{size}";
                var stock = p.OutOfStock.Contains(key) ? 0 : p.LowStock.Contains(key) ? LowStock : DefaultStock;
                product.Variants.Add(new Variant { Color = color, Size = size, Stock = stock });
            }
            db.Products.Add(product);
        }

        await db.SaveChangesAsync(ct);
    }

    private record CatalogFile(List<CategoryRow> Categories, List<ProductRow> Products);

    private record CategoryRow(string Slug, string Name, List<string> Keywords);

    private record ProductRow(
        string Sku, string Name, string Brand, string Category, string Gender,
        decimal Price, decimal? SalePrice, string Description,
        List<string> Colors, List<string> Sizes)
    {
        public List<string> OutOfStock { get; init; } = [];
        public List<string> LowStock { get; init; } = [];
    }
}
