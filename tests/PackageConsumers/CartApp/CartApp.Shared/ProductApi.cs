using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.ServerFunctions;

namespace CartApp.Shared;

public sealed record Product(int Id, string Name, int Price);

/// <summary>The products: ProductCatalog on the server, a generated client in the browser.</summary>
[ServerContract(typeof(ShopJson))]
public interface IProductService
{
    [Query("shop.products.v1", Path = "/api/products", Transfer = true)]
    Task<Product[]> GetProductsAsync(CancellationToken ct);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Product[]))]
public sealed partial class ShopJson : JsonSerializerContext
{
}
