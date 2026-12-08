using Microsoft.EntityFrameworkCore;
using ToolsApi.Data;

namespace ToolsApi.Catalog;

public record SearchFilters
{
    public string? Query { get; init; }
    public string? Category { get; init; }
    public string? Gender { get; init; }
    public string? Size { get; init; }
    public string? Color { get; init; }
    public string? Brand { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public bool InStockOnly { get; init; } = true;
    public string SortBy { get; init; } = "relevance";
    public int Limit { get; init; } = 5;
}

public record ProductSummary(
    int ProductId, string Sku, string Name, string Brand, string Category, string CategoryName, string Gender,
    decimal Price, decimal? OriginalPrice, bool OnSale,
    IReadOnlyList<string> AvailableColors, IReadOnlyList<string> AvailableSizes,
    IReadOnlyList<string>? MatchingVariants, bool LowStock);

public record Alternative(string Relaxed, string Description, int TotalMatches, IReadOnlyList<ProductSummary> Products);

public record SearchResult(
    int TotalMatches, SearchFilters AppliedFilters, IReadOnlyList<ProductSummary> Products,
    IReadOnlyList<Alternative>? Alternatives);

public record VariantInfo(string Color, string Size, string Availability);

public record ProductDetails(ProductSummary Summary, string Description, IReadOnlyList<VariantInfo> Variants);

public record CategoryInfo(string Slug, string Name, int ProductCount, decimal MinPrice, decimal MaxPrice,
    IReadOnlyList<string> Genders, IReadOnlyList<string> Brands);

/// <summary>The store's business logic: what the tools actually do. It knows nothing about LLMs.</summary>
public class CatalogService(StoreDb db)
{
    public async Task<SearchResult> SearchAsync(SearchFilters f, CancellationToken ct = default)
    {
        var (total, products) = await RunSearchAsync(f, ct);
        IReadOnlyList<Alternative>? alternatives = total == 0 ? await FindAlternativesAsync(f, ct) : null;
        return new SearchResult(total, f, products, alternatives);
    }

    /// <summary>
    /// When nothing matches, try dropping one constraint at a time, so the assistant can say exactly what is
    /// closest ("nothing up to 300 ₪, the cheapest in size 38 costs 329.90 ₪") instead of improvising.
    /// </summary>
    private async Task<IReadOnlyList<Alternative>> FindAlternativesAsync(SearchFilters f, CancellationToken ct)
    {
        var options = new List<(string Relaxed, string Description, SearchFilters Filters)>();
        if (f.MaxPrice is not null || f.MinPrice is not null)
            options.Add(("price", "בלי מגבלת המחיר", f with { MaxPrice = null, MinPrice = null, SortBy = "price_asc" }));
        if (f.Size is not null) options.Add(("size", "בכל המידות", f with { Size = null }));
        if (f.Color is not null) options.Add(("color", "בכל הצבעים", f with { Color = null }));
        if (f.Brand is not null) options.Add(("brand", "מכל המותגים", f with { Brand = null }));
        if (f.Query is not null) options.Add(("query", "בלי מילות החיפוש", f with { Query = null }));
        if (f.InStockOnly && (f.Size is not null || f.Color is not null))
            options.Add(("stock", "כולל פריטים שאזלו מהמלאי", f with { InStockOnly = false }));

        var result = new List<Alternative>();
        foreach (var (relaxed, description, filters) in options)
        {
            var (total, products) = await RunSearchAsync(filters with { Limit = 3 }, ct);
            if (total > 0) result.Add(new Alternative(relaxed, description, total, products));
        }

        // No single change helps: show what the category has at all, cheapest first.
        if (result.Count == 0 && f.Category is not null)
        {
            var categoryOnly = new SearchFilters { Category = f.Category, SortBy = "price_asc", Limit = 3 };
            var (total, products) = await RunSearchAsync(categoryOnly, ct);
            if (total > 0) result.Add(new Alternative("all", "כל המוצרים בקטגוריה, בלי שאר הסינונים", total, products));
        }
        return result;
    }

    private async Task<(int Total, List<ProductSummary> Products)> RunSearchAsync(SearchFilters f, CancellationToken ct)
    {
        // Everything SQL can do well is done in SQL; size ranges ("35-38") and Hebrew word matching run in memory.
        var q = db.Products.AsNoTracking().Include(p => p.Category).Include(p => p.Variants).AsQueryable();

        if (f.Category is not null) q = q.Where(p => p.Category.Slug == f.Category);
        if (f.Gender is "men" or "women") q = q.Where(p => p.Gender == f.Gender || p.Gender == "unisex");
        else if (f.Gender is not null) q = q.Where(p => p.Gender == f.Gender);
        if (f.Brand is not null) q = q.Where(p => p.Brand.ToLower() == f.Brand.ToLower());
        if (f.MinPrice is not null) q = q.Where(p => (p.SalePrice ?? p.Price) >= f.MinPrice);
        if (f.MaxPrice is not null) q = q.Where(p => (p.SalePrice ?? p.Price) <= f.MaxPrice);
        if (f.Color is not null) q = q.Where(p => p.Variants.Any(v => v.Color.Contains(f.Color)));

        var candidates = await q.ToListAsync(ct);
        var terms = Normalize.SearchTerms(f.Query);

        var matches = candidates
            .Select(p => (Product: p, Variants: MatchingVariants(p, f), Score: Score(p, terms)))
            .Where(x => x.Variants.Count > 0 && (terms.Count == 0 || x.Score > 0));

        matches = f.SortBy switch
        {
            "price_asc" => matches.OrderBy(x => x.Product.EffectivePrice),
            "price_desc" => matches.OrderByDescending(x => x.Product.EffectivePrice),
            _ => matches.OrderByDescending(x => x.Score).ThenBy(x => x.Product.EffectivePrice),
        };

        var list = matches.ToList();
        var filteredByVariant = f.Size is not null || f.Color is not null;
        var products = list.Take(f.Limit)
            .Select(x => ToSummary(x.Product, filteredByVariant ? x.Variants : null))
            .ToList();
        return (list.Count, products);
    }

    private static List<Variant> MatchingVariants(Product p, SearchFilters f) => p.Variants
        .Where(v => !f.InStockOnly || v.Stock > 0)
        .Where(v => f.Size is null || Normalize.SizeMatches(v.Size, f.Size))
        .Where(v => f.Color is null || v.Color.Contains(f.Color))
        .ToList();

    /// <summary>How many of the search words appear in the product. Every word must match somewhere.</summary>
    private static int Score(Product p, List<string[]> terms)
    {
        if (terms.Count == 0) return 0;
        var name = $"{p.Name} {p.Brand}".ToLowerInvariant();
        var other = $"{p.Category.Name} {p.Category.Keywords} {p.Description}".ToLowerInvariant();
        var score = 0;
        foreach (var forms in terms)
        {
            if (forms.Any(name.Contains)) score += 2;
            else if (forms.Any(other.Contains)) score += 1;
            else return 0;
        }
        return score;
    }

    public async Task<ProductDetails?> GetDetailsAsync(int productId, CancellationToken ct = default)
    {
        var p = await db.Products.AsNoTracking().Include(x => x.Category).Include(x => x.Variants)
            .FirstOrDefaultAsync(x => x.Id == productId, ct);
        if (p is null) return null;

        var variants = p.Variants
            .OrderBy(v => v.Color).ThenBy(v => SizeOrder(v.Size))
            .Select(v => new VariantInfo(v.Color, v.Size, Availability(v.Stock)))
            .ToList();
        return new ProductDetails(ToSummary(p, null), p.Description, variants);
    }

    public async Task<IReadOnlyList<CategoryInfo>> ListCategoriesAsync(CancellationToken ct = default)
    {
        var categories = await db.Categories.AsNoTracking().Include(c => c.Products).OrderBy(c => c.Id).ToListAsync(ct);
        return categories.Where(c => c.Products.Count > 0).Select(c => new CategoryInfo(
            c.Slug, c.Name, c.Products.Count,
            c.Products.Min(p => p.EffectivePrice), c.Products.Max(p => p.EffectivePrice),
            c.Products.Select(p => p.Gender).Distinct().Order().ToList(),
            c.Products.Select(p => p.Brand).Distinct().Order().ToList())).ToList();
    }

    public async Task<IReadOnlyList<string>> CategorySlugsAsync(CancellationToken ct = default) =>
        await db.Categories.AsNoTracking().OrderBy(c => c.Id).Select(c => c.Slug).ToListAsync(ct);

    private static ProductSummary ToSummary(Product p, List<Variant>? matching)
    {
        var inStock = p.Variants.Where(v => v.Stock > 0).ToList();
        return new ProductSummary(
            p.Id, p.Sku, p.Name, p.Brand, p.Category.Slug, p.Category.Name, p.Gender,
            p.EffectivePrice, p.SalePrice is null ? null : p.Price, p.SalePrice is not null,
            inStock.Select(v => v.Color).Distinct().ToList(),
            inStock.Select(v => v.Size).Distinct().OrderBy(SizeOrder).ToList(),
            matching?.Select(v => $"{v.Color} / {v.Size}{(v.Stock == 0 ? " (אזל)" : "")}").ToList(),
            matching is not null && matching.Count > 0 && matching.All(v => v.Stock <= CatalogSeeder.LowStock));
    }

    private static string Availability(int stock) =>
        stock == 0 ? "out_of_stock" : stock <= CatalogSeeder.LowStock ? "low_stock" : "in_stock";

    private static readonly string[] ApparelOrder = ["XS", "S", "M", "L", "XL", "XXL"];

    private static decimal SizeOrder(string size)
    {
        var i = Array.IndexOf(ApparelOrder, size);
        if (i >= 0) return i;
        var number = size.Split('-')[0];
        return decimal.TryParse(number, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 999;
    }
}
