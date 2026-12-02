using System.Diagnostics;
using System.Text.RegularExpressions;
using CloudMart.BuildingBlocks.Diagnostics;
using CloudMart.Catalog.Contracts;
using CloudMart.Catalog.Models;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver;

namespace CloudMart.Catalog.Data;

public sealed class CatalogRepository(IMongoDatabase database)
{
    private static readonly string[] Categories =
        ["Laptop", "Phone", "Audio", "Camera", "Gaming", "Accessories"];

    private static readonly string[] Brands =
        ["Aurora", "Nimbus", "Vertex", "Kanso", "Orbit", "Lumen"];

    private static readonly string[] Adjectives =
        ["Wireless", "Compact", "Pro", "Ultra", "Smart", "Studio", "Portable", "Mechanical", "Noise-Cancelling"];

    private static readonly string[] Nouns =
        ["Headphones", "Keyboard", "Mouse", "Monitor", "Speaker", "Camera", "Phone", "Laptop", "Charger", "Controller"];

    private static readonly string[] TagPool =
        ["wireless", "bluetooth", "usb-c", "gaming", "premium", "portable", "4k", "mechanical", "fast-charge", "noise-cancelling"];

    private readonly IMongoCollection<Product> _products = database.GetCollection<Product>("products");

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var indexes = new List<CreateIndexModel<Product>>
        {
            new(
                Builders<Product>.IndexKeys.Ascending(product => product.Sku),
                new CreateIndexOptions { Unique = true, Name = "ux_products_sku" }),
            new(
                Builders<Product>.IndexKeys
                    .Ascending(product => product.Category)
                    .Ascending(product => product.IsActive)
                    .Descending(product => product.Price),
                new CreateIndexOptions { Name = "ix_products_category_active_price" }),
            new(
                Builders<Product>.IndexKeys.Descending(product => product.CreatedAt),
                new CreateIndexOptions { Name = "ix_products_created_at" }),
            // The list endpoint always filters on isActive before counting and
            // paging. Without a dedicated index that count is a collection scan
            // over every product, which dominates CPU on small lab machines.
            new(
                Builders<Product>.IndexKeys.Ascending(product => product.IsActive),
                new CreateIndexOptions { Name = "ix_products_active" }),
            new(
                Builders<Product>.IndexKeys
                    .Text("name")
                    .Text("description")
                    .Text("tags"),
                new CreateIndexOptions
                {
                    Name = "ix_products_text",
                    Weights = new BsonDocument
                    {
                        ["name"] = 10,
                        ["tags"] = 5,
                        ["description"] = 1
                    }
                })
        };

        await _products.Indexes.CreateManyAsync(indexes, cancellationToken);
        await _products.Indexes.CreateOneAsync(
            new CreateIndexModel<Product>(
                Builders<Product>.IndexKeys.Ascending(product => product.Price),
                new CreateIndexOptions { Name = "ix_products_price" }),
            cancellationToken: cancellationToken);
    }

    public async Task<ProductPage> SearchAsync(ProductQuery query, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var mode = NormalizeMode(query.Mode);
        var stopwatch = Stopwatch.StartNew();

        var filter = BuildFilter(query, mode);
        var sort = BuildSort(query, mode);

        var total = await _products.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        var items = await _products.Find(filter)
            .Sort(sort)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(cancellationToken);

        stopwatch.Stop();
        var elapsed = stopwatch.Elapsed.TotalMilliseconds;

        CloudMartDiagnostics.CatalogSearchDuration.Record(
            elapsed,
            new KeyValuePair<string, object?>("query.mode", mode),
            new KeyValuePair<string, object?>("query.has_search", !string.IsNullOrWhiteSpace(query.Search)));

        var hint = mode == "regex"
            ? "COLLSCAN: regex on name/description cannot use the text index"
            : !string.IsNullOrWhiteSpace(query.Search)
                ? "$text index: ix_products_text"
                : "browse mode: compound/createdAt indexes may be used";

        return new ProductPage(
            items.Select(ProductDto.From).ToList(),
            total,
            page,
            pageSize,
            mode,
            Math.Round(elapsed, 2),
            hint);
    }

    public async Task<ProductDto?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Product>.Filter.And(
            Builders<Product>.Filter.Eq(product => product.Id, id),
            Builders<Product>.Filter.Eq(product => product.IsActive, true));

        var product = await _products.Find(filter).FirstOrDefaultAsync(cancellationToken);
        return product is null ? null : ProductDto.From(product);
    }

    public async Task<IReadOnlyList<CategoryCount>> GetCategoryCountsAsync(CancellationToken cancellationToken = default)
    {
        var result = await _products.Aggregate()
            .Match(product => product.IsActive)
            .Group(
                product => product.Category,
                group => new { Category = group.Key, Count = group.Count() })
            .SortByDescending(item => item.Count)
            .ToListAsync(cancellationToken);

        return result
            .Select(item => new CategoryCount(item.Category, item.Count))
            .ToList();
    }

    public async Task<bool> SkuExistsAsync(string sku, CancellationToken cancellationToken = default)
    {
        return await _products.Find(product => product.Sku == sku)
            .AnyAsync(cancellationToken);
    }

    public Task InsertAsync(Product product, CancellationToken cancellationToken = default) =>
        _products.InsertOneAsync(product, cancellationToken: cancellationToken);

    public async Task<ReserveStockResponse> ReserveAsync(
        string id,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0)
        {
            return new ReserveStockResponse(false, "Quantity must be greater than zero.", null);
        }

        var filter = Builders<Product>.Filter.And(
            Builders<Product>.Filter.Eq(product => product.Id, id),
            Builders<Product>.Filter.Eq(product => product.IsActive, true),
            Builders<Product>.Filter.Gte(product => product.Stock, quantity));

        var update = Builders<Product>.Update.Inc(product => product.Stock, -quantity);
        var options = new FindOneAndUpdateOptions<Product> { ReturnDocument = ReturnDocument.After };

        var reserved = await _products.FindOneAndUpdateAsync(filter, update, options, cancellationToken);
        if (reserved is not null)
        {
            return new ReserveStockResponse(true, null, ProductDto.From(reserved));
        }

        var exists = await _products.Find(product => product.Id == id)
            .AnyAsync(cancellationToken);

        return new ReserveStockResponse(
            false,
            exists ? "Insufficient stock or product is inactive." : "Product not found.",
            null);
    }

    public async Task<ProductDto?> ReleaseAsync(
        string id,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        if (quantity <= 0)
        {
            return null;
        }

        var update = Builders<Product>.Update.Inc(product => product.Stock, quantity);
        var options = new FindOneAndUpdateOptions<Product> { ReturnDocument = ReturnDocument.After };
        var product = await _products.FindOneAndUpdateAsync(
            Builders<Product>.Filter.Eq(item => item.Id, id),
            update,
            options,
            cancellationToken);

        return product is null ? null : ProductDto.From(product);
    }

    public async Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        await _products.CountDocumentsAsync(FilterDefinition<Product>.Empty, cancellationToken: cancellationToken);

    public async Task<SeedResponse> SeedAsync(
        int count,
        bool reset,
        CancellationToken cancellationToken = default)
    {
        count = Math.Clamp(count, 1, 200_000);

        if (reset)
        {
            await _products.DeleteManyAsync(FilterDefinition<Product>.Empty, cancellationToken);
        }

        var existing = await CountAsync(cancellationToken);
        var toInsert = Math.Max(0, count - (int)existing);
        var random = new Random(20260101 + (int)existing);

        for (var offset = 0; offset < toInsert; offset += 1_000)
        {
            var batchSize = Math.Min(1_000, toInsert - offset);
            var batch = new List<Product>(batchSize);

            for (var i = 0; i < batchSize; i++)
            {
                var index = (int)existing + offset + i;
                var category = Categories[index % Categories.Length];
                var adjective = Adjectives[index % Adjectives.Length];
                var noun = Nouns[(index / 3) % Nouns.Length];
                var brand = Brands[index % Brands.Length];
                var price = decimal.Round(19m + (decimal)(random.NextDouble() * 1_480), 2);
                var tags = new List<string>
                {
                    category.ToLowerInvariant(),
                    TagPool[index % TagPool.Length],
                    TagPool[(index * 7 + 3) % TagPool.Length]
                }.Distinct().ToList();

                batch.Add(new Product
                {
                    Sku = $"CM-{index + 1:D7}",
                    Name = $"{adjective} {brand} {noun} {index + 1:D5}",
                    Description =
                        $"{adjective} {noun.ToLowerInvariant()} from {brand}. {category} category. " +
                        $"Designed for {TagPool[(index * 3) % TagPool.Length]} use with a two-year warranty.",
                    Category = category,
                    Brand = brand,
                    Price = price,
                    Stock = 50 + (index % 500),
                    Rating = Math.Round(3.0 + random.NextDouble() * 2.0, 2),
                    Tags = tags,
                    IsActive = true,
                    CreatedAt = DateTime.UtcNow.AddDays(-(index % 365)).AddMinutes(-(index % 1440))
                });
            }

            await _products.InsertManyAsync(batch, cancellationToken: cancellationToken);
        }

        await EnsureIndexesAsync(cancellationToken);
        var total = await CountAsync(cancellationToken);
        return new SeedResponse(toInsert, total, count);
    }

    public async Task<QueryExplainResult> ExplainSearchAsync(
        ProductQuery query,
        CancellationToken cancellationToken = default)
    {
        var mode = NormalizeMode(query.Mode);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var filter = BuildBsonFilter(query, mode);
        var findCommand = new BsonDocument
        {
            ["find"] = "products",
            ["filter"] = filter,
            ["skip"] = (page - 1) * pageSize,
            ["limit"] = pageSize
        };

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            if (mode == "text")
            {
                // Mirror SearchAsync: text mode ranks by relevance instead of
                // sorting by createdAt.
                findCommand["sort"] = new BsonDocument("score", new BsonDocument("$meta", "textScore"));
            }
            else
            {
                // Regex cannot use the text index. Force a natural scan so the
                // explain shows the full filter cost; without the hint Mongo
                // can walk ix_products_created_at for the sort and stop after
                // the first few regex matches, hiding the COLLSCAN that
                // CountDocumentsAsync performs for the real page request.
                findCommand["sort"] = new BsonDocument("createdAt", -1);
                findCommand["hint"] = new BsonDocument("$natural", 1);
            }
        }
        else
        {
            findCommand["sort"] = new BsonDocument("createdAt", -1);
        }

        var command = new BsonDocument
        {
            ["explain"] = findCommand,
            ["verbosity"] = "executionStats"
        };

        var explain = await database.RunCommandAsync<BsonDocument>(command, cancellationToken: cancellationToken);

        var executionStats = explain.GetValue("executionStats", new BsonDocument()).AsBsonDocument;
        var plan = explain["queryPlanner"]["winningPlan"].AsBsonDocument;

        return new QueryExplainResult(
            mode,
            GetInt64(executionStats, "executionTimeMillis"),
            (int)GetInt64(executionStats, "totalDocsExamined"),
            (int)GetInt64(executionStats, "totalKeysExamined"),
            (int)GetInt64(executionStats, "nReturned"),
            ExtractPlanStages(plan),
            explain.ToJson(new JsonWriterSettings { Indent = true }));
    }

    public static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return "text";
        }

        return mode.Trim().ToLowerInvariant() switch
        {
            "optimized" or "text" or "text-index" => "text",
            "naive" or "regex" or "collscan" => "regex",
            _ => throw new ArgumentException("mode must be 'optimized' (text index) or 'naive' (regex).")
        };
    }

    private static FilterDefinition<Product> BuildFilter(ProductQuery query, string mode)
    {
        var builder = Builders<Product>.Filter;
        var filters = new List<FilterDefinition<Product>>
        {
            builder.Eq(product => product.IsActive, true)
        };

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            filters.Add(builder.Eq(product => product.Category, query.Category.Trim()));
        }

        if (query.MinPrice is not null)
        {
            filters.Add(builder.Gte(product => product.Price, query.MinPrice.Value));
        }

        if (query.MaxPrice is not null)
        {
            filters.Add(builder.Lte(product => product.Price, query.MaxPrice.Value));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            if (mode == "regex")
            {
                var regex = new BsonRegularExpression(Regex.Escape(query.Search.Trim()), "i");
                filters.Add(builder.Or(
                    builder.Regex(product => product.Name, regex),
                    builder.Regex(product => product.Description, regex)));
            }
            else
            {
                filters.Add(builder.Text(query.Search.Trim()));
            }
        }

        return builder.And(filters);
    }

    private static SortDefinition<Product> BuildSort(ProductQuery query, string mode)
    {
        if (mode == "text" && !string.IsNullOrWhiteSpace(query.Search))
        {
            return Builders<Product>.Sort.MetaTextScore("textScore");
        }

        return query.Sort?.Trim().ToLowerInvariant() switch
        {
            "price_asc" or "price-asc" => Builders<Product>.Sort.Ascending(product => product.Price),
            "price_desc" or "price-desc" => Builders<Product>.Sort.Descending(product => product.Price),
            "rating" or "rating_desc" => Builders<Product>.Sort.Descending(product => product.Rating),
            _ => Builders<Product>.Sort.Descending(product => product.CreatedAt)
        };
    }

    private static BsonDocument BuildBsonFilter(ProductQuery query, string mode)
    {
        var filter = new BsonDocument("isActive", true);

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            filter["category"] = query.Category.Trim();
        }

        if (query.MinPrice is not null || query.MaxPrice is not null)
        {
            var price = new BsonDocument();
            if (query.MinPrice is not null)
            {
                price["$gte"] = new BsonDecimal128((Decimal128)query.MinPrice.Value);
            }

            if (query.MaxPrice is not null)
            {
                price["$lte"] = new BsonDecimal128((Decimal128)query.MaxPrice.Value);
            }

            filter["price"] = price;
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            if (mode == "regex")
            {
                var escaped = Regex.Escape(query.Search.Trim());
                filter["$or"] = new BsonArray
                {
                    new BsonDocument("name", new BsonRegularExpression(escaped, "i")),
                    new BsonDocument("description", new BsonRegularExpression(escaped, "i"))
                };
            }
            else
            {
                filter["$text"] = new BsonDocument("$search", query.Search.Trim());
            }
        }

        return filter;
    }

    private static long GetInt64(BsonDocument document, string name)
    {
        if (!document.TryGetValue(name, out var value))
        {
            return 0;
        }

        return value switch
        {
            BsonInt32 int32 => int32.Value,
            BsonInt64 int64 => int64.Value,
            BsonDouble number => (long)number.Value,
            _ => 0
        };
    }

    private static IReadOnlyList<string> ExtractPlanStages(BsonDocument plan)
    {
        var stages = new List<string>();
        BsonDocument? current = plan;

        while (current is not null)
        {
            if (current.TryGetValue("stage", out var stage))
            {
                var label = stage.IsString ? stage.AsString : stage.ToJson();
                if (current.TryGetValue("indexName", out var indexName))
                {
                    label += $" (index={indexName})";
                }

                stages.Add(label);
            }

            current = current.TryGetValue("inputStage", out var inputStage)
                ? inputStage as BsonDocument
                : current.TryGetValue("inputStages", out var inputStages) && inputStages is BsonArray array && array.Count > 0
                    ? array[0] as BsonDocument
                    : null;
        }

        return stages;
    }
}
