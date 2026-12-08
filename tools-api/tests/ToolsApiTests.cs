using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using ToolsApi.Catalog;

namespace ToolsApi.Tests;

/// <summary>Starts the real API on a fresh SQLite file seeded from catalog.json.</summary>
public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"store-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Store", $"Data Source={_db};Pooling=False");
        builder.UseSetting("Database:Provider", "sqlite");
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { File.Delete(_db); } catch (IOException) { }
    }
}

public class ToolsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private readonly HttpClient _http = factory.CreateClient();

    private async Task<JsonElement> Call(string tool, object args)
    {
        var response = await _http.PostAsJsonAsync($"/tools/{tool}", args);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement[] Products(JsonElement body) =>
        body.GetProperty("result").GetProperty("products").EnumerateArray().ToArray();

    [Fact]
    public async Task Lists_three_tools_with_json_schemas()
    {
        var tools = await _http.GetFromJsonAsync<JsonElement>("/tools");
        var names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Equal(["search_products", "get_product_details", "list_categories"], names);
        Assert.All(tools.EnumerateArray(), t => Assert.Equal("object", t.GetProperty("parameters").GetProperty("type").GetString()));
    }

    [Fact]
    public async Task The_assignment_example_returns_only_matching_in_stock_products()
    {
        // "אני מחפשת נעלי ספורט לבנות במידה 38 עד 300 ש"ח"
        var body = await Call("search_products", new { query = "נעלי ספורט", gender = "women", size = "38", max_price = 300, limit = 10 });

        var products = Products(body);
        Assert.NotEmpty(products);
        Assert.All(products, p =>
        {
            Assert.True(p.GetProperty("price").GetDecimal() <= 300);
            Assert.Contains(p.GetProperty("gender").GetString(), new[] { "women", "unisex" });
            Assert.Contains(p.GetProperty("matching_variants").EnumerateArray(), v => v.GetString()!.EndsWith("/ 38"));
        });
        // Velox Breeze is pink or white; pink in 38 is out of stock, so only white is offered.
        var breeze = products.Single(p => p.GetProperty("sku").GetString() == "RUN-W-101");
        Assert.Equal(["לבן / 38"], breeze.GetProperty("matching_variants").EnumerateArray().Select(v => v.GetString()));
    }

    [Fact]
    public async Task Reads_the_example_as_white_shoes_in_size_38()
    {
        // The same sentence read as "white sports shoes": color "לבנות" is normalized to "לבן".
        var body = await Call("search_products", new { query = "נעלי ספורט", color = "לבנות", size = "38", max_price = 300, limit = 10 });
        var products = Products(body);
        Assert.Equal(["TRN-W-201", "LIF-W-301", "RUN-W-101"], products.Select(p => p.GetProperty("sku").GetString()));
        Assert.All(products, p => Assert.All(p.GetProperty("matching_variants").EnumerateArray(), v => Assert.Equal("לבן / 38", v.GetString())));
    }

    [Fact]
    public async Task Filters_by_sale_price_and_reports_the_original_price()
    {
        var body = await Call("search_products", new { category = "running-shoes", gender = "women", max_price = 300 });
        var flow = Products(body).Single(p => p.GetProperty("sku").GetString() == "RUN-W-102");
        Assert.Equal(299.90m, flow.GetProperty("price").GetDecimal());
        Assert.Equal(349.90m, flow.GetProperty("original_price").GetDecimal());
        Assert.True(flow.GetProperty("on_sale").GetBoolean());
    }

    [Fact]
    public async Task When_nothing_matches_suggests_the_closest_alternatives()
    {
        // Pink running shoes in 38 exist, but are out of stock.
        var body = await Call("search_products", new { category = "running-shoes", color = "ורוד", size = "38", gender = "women" });
        var result = body.GetProperty("result");
        Assert.Equal(0, result.GetProperty("total_matches").GetInt32());
        var relaxed = result.GetProperty("alternatives").EnumerateArray().Select(a => a.GetProperty("relaxed").GetString()).ToList();
        Assert.Contains("stock", relaxed);
        Assert.Contains("size", relaxed);
    }

    [Fact]
    public async Task When_no_single_change_helps_shows_the_whole_category_cheapest_first()
    {
        var body = await Call("search_products", new { category = "basketball-shoes", size = "38", max_price = 300 });
        var alternative = body.GetProperty("result").GetProperty("alternatives").EnumerateArray().Single();
        Assert.Equal("all", alternative.GetProperty("relaxed").GetString());
        var prices = alternative.GetProperty("products").EnumerateArray().Select(p => p.GetProperty("price").GetDecimal()).ToList();
        Assert.Equal(prices.Order(), prices);
    }

    [Fact]
    public async Task A_shoe_size_matches_a_sock_size_range()
    {
        var body = await Call("search_products", new { category = "socks", size = "38" });
        var socks = Assert.Single(Products(body));
        Assert.Contains(socks.GetProperty("matching_variants").EnumerateArray(), v => v.GetString()!.EndsWith("35-38"));
    }

    [Theory]
    [InlineData("{\"category\":\"shoes\"}", "Valid categories")]
    [InlineData("{\"gender\":\"aliens\"}", "Unknown gender")]
    [InlineData("{\"limit\":\"many\"}", "Invalid arguments")]
    [InlineData("{\"min_price\":300,\"max_price\":100}", "min_price")]
    public async Task Bad_arguments_return_an_error_the_model_can_act_on(string json, string expected)
    {
        var response = await _http.PostAsync("/tools/search_products", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Contains(expected, body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Product_details_include_availability_per_variant()
    {
        var search = await Call("search_products", new { query = "Velox Breeze", gender = "women" });
        var id = Products(search).First(p => p.GetProperty("sku").GetString() == "RUN-W-101").GetProperty("product_id").GetInt32();

        var details = (await Call("get_product_details", new { product_id = id })).GetProperty("result");
        var variants = details.GetProperty("variants").EnumerateArray().ToList();
        Assert.Contains(variants, v => v.GetProperty("color").GetString() == "ורוד" && v.GetProperty("size").GetString() == "38"
                                        && v.GetProperty("availability").GetString() == "out_of_stock");
        Assert.Contains(variants, v => v.GetProperty("color").GetString() == "לבן" && v.GetProperty("size").GetString() == "38"
                                        && v.GetProperty("availability").GetString() == "low_stock");
    }

    [Fact]
    public async Task Unknown_product_and_unknown_tool_are_reported()
    {
        var details = await Call("get_product_details", new { product_id = 99999 });
        Assert.False(details.GetProperty("ok").GetBoolean());

        var response = await _http.PostAsJsonAsync("/tools/delete_everything", new { });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Categories_have_counts_and_price_ranges()
    {
        var categories = (await Call("list_categories", new { })).GetProperty("result").GetProperty("categories").EnumerateArray().ToList();
        var running = categories.Single(c => c.GetProperty("slug").GetString() == "running-shoes");
        Assert.True(running.GetProperty("product_count").GetInt32() > 0);
        Assert.True(running.GetProperty("min_price").GetDecimal() <= running.GetProperty("max_price").GetDecimal());
    }
}

public class NormalizeTests
{
    [Theory]
    [InlineData("38", "38")]
    [InlineData("38.0", "38")]
    [InlineData("38,5", "38.5")]
    [InlineData(" m ", "M")]
    [InlineData("מדיום", "M")]
    [InlineData("", null)]
    public void Size(string input, string? expected) => Assert.Equal(expected, Normalize.Size(input));

    [Theory]
    [InlineData("35-38", "38", true)]
    [InlineData("35-38", "39", false)]
    [InlineData("38.5", "38", false)]
    public void Size_ranges(string variant, string wanted, bool matches) =>
        Assert.Equal(matches, Normalize.SizeMatches(variant, wanted));

    [Theory]
    [InlineData("לבן", "לבן")]
    [InlineData("לבנות", "לבן")]
    [InlineData("לבנה", "לבן")]
    [InlineData("שחורים", "שחור")]
    [InlineData("אדומה", "אדום")]
    [InlineData("ירוק זית", "ירוק זית")]
    [InlineData("תכלת", "תכלת")]
    [InlineData("בורדו", "בורדו")]
    public void Color(string input, string expected) => Assert.Equal(expected, Normalize.Color(input));

    [Theory]
    [InlineData("נשים", "women")]
    [InlineData("Women", "women")]
    [InlineData("ילדים", "kids")]
    [InlineData("robots", null)]
    public void Gender(string input, string? expected) => Assert.Equal(expected, Normalize.Gender(input));

    [Fact]
    public void Search_terms_drop_stop_words_and_numbers_and_strip_hebrew_prefixes()
    {
        var terms = Normalize.SearchTerms("אני מחפשת נעליים לריצה עד 300 ש\"ח");
        Assert.Equal([["נעליים"], ["לריצה", "ריצה"]], terms);
    }
}
