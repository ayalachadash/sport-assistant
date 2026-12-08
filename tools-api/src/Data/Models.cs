namespace ToolsApi.Data;

public class Category
{
    public int Id { get; set; }
    public required string Slug { get; set; }
    public required string Name { get; set; }

    /// <summary>Hebrew search words for this category, separated by '|'.</summary>
    public string Keywords { get; set; } = "";

    public List<Product> Products { get; set; } = [];
}

public class Product
{
    public int Id { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public required string Brand { get; set; }
    public int CategoryId { get; set; }
    public Category Category { get; set; } = null!;

    /// <summary>men | women | unisex | kids</summary>
    public required string Gender { get; set; }

    public decimal Price { get; set; }

    /// <summary>Set when the product is on sale; the customer pays this instead of Price.</summary>
    public decimal? SalePrice { get; set; }

    public string Description { get; set; } = "";
    public List<Variant> Variants { get; set; } = [];

    public decimal EffectivePrice => SalePrice ?? Price;
}

/// <summary>One sellable combination of color and size, with its stock.</summary>
public class Variant
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public required string Color { get; set; }
    public required string Size { get; set; }
    public int Stock { get; set; }
}
