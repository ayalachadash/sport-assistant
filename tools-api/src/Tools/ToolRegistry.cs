using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ToolsApi.Catalog;

namespace ToolsApi.Tools;

/// <summary>A tool error the model can read and correct, such as an unknown category.</summary>
public class ToolArgumentException(string message) : Exception(message);

/// <summary>What GET /tools returns: the same shape an LLM expects for function calling.</summary>
public record ToolDefinition(string Name, string Description, JsonObject Parameters);

/// <summary>
/// The tools the model can use. Each tool has a definition (name, description, JSON schema), which the
/// Python agent fetches at startup and passes to the LLM, and a handler that runs it against the catalog.
/// Adding a tool is a change in this file only.
/// </summary>
public class ToolRegistry
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private delegate Task<object> Handler(JsonElement args, CatalogService catalog, CancellationToken ct);

    private readonly Dictionary<string, (ToolDefinition Definition, Handler Run)> _tools = new();

    public ToolRegistry()
    {
        Add(new ToolDefinition(
                "search_products",
                "Search the store catalog. Returns only products that exist, with their real current price " +
                "(the sale price when on sale) and the colors and sizes in stock. When nothing matches, " +
                "'alternatives' shows what is found if one constraint is dropped (price, size, color, brand, query, stock).",
                Schema(new()
                {
                    ["query"] = Prop("string", "Free-text Hebrew or English words to match in name, brand or description, e.g. 'ריצה' or 'Velox'. Leave out when category covers it."),
                    ["category"] = Prop("string", "Category slug from list_categories, e.g. 'running-shoes'."),
                    ["gender"] = Enum("Who it is for. 'men' and 'women' also include unisex products.", Normalize.Genders),
                    ["size"] = Prop("string", "Size as written in the catalog: shoes '38' or '38.5', clothes 'XS'-'XXL', kids clothes by age '6'-'14'."),
                    ["color"] = Prop("string", "Color in Hebrew, e.g. 'שחור', 'לבן', 'ורוד'."),
                    ["brand"] = Prop("string", "Brand name, e.g. 'Velox'."),
                    ["min_price"] = Prop("number", "Minimum price in ILS."),
                    ["max_price"] = Prop("number", "Maximum price in ILS, inclusive. 'עד 300' means max_price 300."),
                    ["in_stock_only"] = Prop("boolean", "Default true: only colors/sizes that are in stock."),
                    ["sort_by"] = Enum("Default 'relevance'.", ["relevance", "price_asc", "price_desc"]),
                    ["limit"] = Prop("integer", "How many products to return, 1-10. Default 5."),
                })),
            SearchProducts);

        Add(new ToolDefinition(
                "get_product_details",
                "Full details of one product: description, price, and every color/size with its availability " +
                "(in_stock, low_stock, out_of_stock). Use it before answering questions about a specific product.",
                Schema(new() { ["product_id"] = Prop("integer", "product_id from search_products.") }, required: ["product_id"])),
            GetProductDetails);

        Add(new ToolDefinition(
                "list_categories",
                "All categories with their slug, product count, price range, genders and brands. " +
                "Use it to map the customer's words to a category, or to answer 'what do you sell?'.",
                Schema(new())),
            async (_, catalog, ct) => new { Categories = await catalog.ListCategoriesAsync(ct) });
    }

    public IEnumerable<ToolDefinition> Definitions => _tools.Values.Select(t => t.Definition);

    public bool Exists(string name) => _tools.ContainsKey(name);

    public Task<object> RunAsync(string name, JsonElement args, CatalogService catalog, CancellationToken ct) =>
        _tools.TryGetValue(name, out var tool)
            ? tool.Run(args, catalog, ct)
            : throw new ToolArgumentException($"Unknown tool '{name}'.");

    private void Add(ToolDefinition definition, Handler run) => _tools[definition.Name] = (definition, run);

    private record SearchArgs(
        string? Query, string? Category, string? Gender, string? Size, string? Color, string? Brand,
        decimal? MinPrice, decimal? MaxPrice, bool? InStockOnly, string? SortBy, int? Limit);

    private static async Task<object> SearchProducts(JsonElement json, CatalogService catalog, CancellationToken ct)
    {
        var a = Parse<SearchArgs>(json);

        string? category = Blank(a.Category)?.ToLowerInvariant();
        if (category is not null)
        {
            var slugs = await catalog.CategorySlugsAsync(ct);
            if (!slugs.Contains(category))
                throw new ToolArgumentException($"Unknown category '{a.Category}'. Valid categories: {string.Join(", ", slugs)}.");
        }

        string? gender = null;
        if (Blank(a.Gender) is { } g)
            gender = Normalize.Gender(g) ?? throw new ToolArgumentException(
                $"Unknown gender '{g}'. Use one of: {string.Join(", ", Normalize.Genders)}.");

        if (a.MinPrice < 0 || a.MaxPrice < 0) throw new ToolArgumentException("Prices cannot be negative.");
        if (a.MinPrice > a.MaxPrice) throw new ToolArgumentException("min_price is greater than max_price.");

        var sortBy = Blank(a.SortBy) ?? "relevance";
        if (sortBy is not ("relevance" or "price_asc" or "price_desc"))
            throw new ToolArgumentException("sort_by must be relevance, price_asc or price_desc.");

        return await catalog.SearchAsync(new SearchFilters
        {
            Query = Blank(a.Query),
            Category = category,
            Gender = gender,
            Size = Normalize.Size(a.Size),
            Color = Normalize.Color(a.Color),
            Brand = Blank(a.Brand),
            MinPrice = a.MinPrice,
            MaxPrice = a.MaxPrice,
            InStockOnly = a.InStockOnly ?? true,
            SortBy = sortBy,
            Limit = Math.Clamp(a.Limit ?? 5, 1, 10),
        }, ct);
    }

    private record DetailsArgs(int? ProductId);

    private static async Task<object> GetProductDetails(JsonElement json, CatalogService catalog, CancellationToken ct)
    {
        var id = Parse<DetailsArgs>(json).ProductId ?? throw new ToolArgumentException("product_id is required.");
        return await catalog.GetDetailsAsync(id, ct)
            ?? throw new ToolArgumentException($"No product with product_id {id}. Use search_products to find products.");
    }

    private static T Parse<T>(JsonElement json)
    {
        if (json.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) json = JsonDocument.Parse("{}").RootElement;
        if (json.ValueKind != JsonValueKind.Object) throw new ToolArgumentException("Arguments must be a JSON object.");
        try
        {
            return json.Deserialize<T>(Json)!;
        }
        catch (JsonException e)
        {
            throw new ToolArgumentException($"Invalid arguments: {e.Message}");
        }
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static JsonObject Prop(string type, string description) =>
        new() { ["type"] = type, ["description"] = description };

    private static JsonObject Enum(string description, string[] values) =>
        new() { ["type"] = "string", ["description"] = description, ["enum"] = new JsonArray(values.Select(v => (JsonNode)v!).ToArray()) };

    private static JsonObject Schema(JsonObject properties, string[]? required = null) => new()
    {
        ["type"] = "object",
        ["properties"] = properties,
        ["required"] = new JsonArray((required ?? []).Select(r => (JsonNode)r!).ToArray()),
    };
}
