using CartApp.Shared;

namespace CartApp.Server;

public sealed class ProductCatalog : IProductService
{
    private static readonly Product[] Products = [new(1, "Mug", 12), new(2, "Shirt", 25), new(3, "Sticker", 3)];

    public Task<Product[]> GetProductsAsync(CancellationToken ct) => Task.FromResult(Products);
}
