using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetWasm.UI.ServerFunctions.Tests;

public enum Shade
{
    Light,
    Dark,
}

internal class Entity
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}

internal sealed class Product : Entity
{
    public decimal Price { get; set; }

    [JsonPropertyName("sku_code")]
    public string? Sku { get; set; }

    [JsonIgnore]
    public string Secret { get; set; } = "kept";

    public Shade Shade { get; set; }
}

internal readonly record struct Point(double X, double Y);

internal sealed record Everything(
    bool Flag,
    sbyte Tiny,
    byte Small,
    short Short,
    ushort UShort,
    int Int,
    uint UInt,
    long Long,
    ulong ULong,
    float Single,
    double Double,
    decimal Money,
    string Text,
    string? NoText,
    Guid Id,
    DateTime When,
    DateTimeOffset At,
    DateOnly Day,
    TimeOnly Time,
    TimeSpan Span,
    Shade Shade,
    Shade? NoShade,
    int? Maybe,
    byte[] Bytes,
    int[] Numbers,
    List<string> Words,
    IReadOnlyList<Point> Points,
    Dictionary<string, int> Counts,
    Product[] Products,
    Everything? Child);

internal interface ICodecApi : IServerContract
{
    [Query("codec.everything.v1")]
    Task<Everything> EverythingAsync(CancellationToken cancellationToken);

    [Query("codec.products.v1")]
    Task<List<Product>?> ProductsAsync(CancellationToken cancellationToken);

    [Query("codec.number.v1")]
    Task<int> NumberAsync(CancellationToken cancellationToken);
}

public sealed class ServerCodecTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly Product Product = new() { Id = 7, Name = "Lamp", Price = 12.50m, Sku = "L-7", Secret = "not sent", Shade = Shade.Dark };

    private static readonly Everything Sample = new(
        true, -8, 200, -300, 60000, -70000, 4000000000, long.MinValue, ulong.MaxValue, 1.5f, -2.25, 79228162514264337593543950335m,
        "héllo \"wörld\" \n 🙂", null, Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"),
        new DateTime(2026, 12, 20, 20, 56, 1, 123, DateTimeKind.Utc), new DateTimeOffset(2026, 12, 20, 20, 56, 1, TimeSpan.FromHours(1)),
        new DateOnly(2026, 12, 20), new TimeOnly(20, 56, 1), TimeSpan.FromMinutes(-90.5), Shade.Dark, null, 42,
        [0, 1, 255], [1, -1, int.MaxValue], ["a", ""], [new(1, 2), new(-0.5, 1e300)], new() { ["x"] = 1, ["Y"] = -2 },
        [Product], new(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "", null, Guid.Empty, DateTime.UnixEpoch, default, default, default, default,
            Shade.Light, Shade.Light, null, [], [], [], [], [], [], null));

    private static ServerCodec<T> Codec<T>(ServerOperation<T> operation, ServerFormat format)
    {
        var client = format == ServerFormat.MessagePack
            ? ClientApp.Resolve<ICodecApi>(static s => s.AddServerClient<ICodecApi>(o => o.UseMessagePack()))
            : ClientApp.Resolve<ICodecApi>(static s => s.AddServerClient<ICodecApi>());
        var codec = ((IServerCodecSource)client).GetCodec(operation)!;
        Assert.Equal(format, codec.Format);
        return codec;
    }

    [Theory]
    [InlineData(ServerFormat.Json)]
    [InlineData(ServerFormat.MessagePack)]
    public void Values_round_trip(ServerFormat format)
    {
        var codec = Codec(CodecApiOperations.EverythingAsync, format);

        var read = codec.Deserialize(codec.Serialize(Sample));

        AssertSame(Sample, read);
        AssertSame(Sample.Child!, read.Child!);
        Assert.Equal("kept", read.Products[0].Secret);
        AssertSame(Sample, codec.FromTransfer(codec.ToTransfer(Sample)));
    }

    [Theory]
    [InlineData(ServerFormat.Json)]
    [InlineData(ServerFormat.MessagePack)]
    public void Null_and_primitive_results_round_trip(ServerFormat format)
    {
        var products = Codec(CodecApiOperations.ProductsAsync, format);
        var number = Codec(CodecApiOperations.NumberAsync, format);

        Assert.Null(products.Deserialize(products.Serialize(null)));
        Assert.Equal(-12345, number.Deserialize(number.Serialize(-12345)));
    }

    [Fact]
    public void JSON_is_what_System_Text_Json_writes_with_web_defaults()
    {
        var codec = Codec(CodecApiOperations.EverythingAsync, ServerFormat.Json);

        var written = Encoding.UTF8.GetString(codec.Serialize(Sample));

        Assert.Equal(JsonSerializer.Serialize(Sample, Web), written);
        AssertSame(Sample, codec.Deserialize(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Sample, Web))));
    }

    [Fact]
    public void JSON_reads_like_System_Text_Json_with_web_defaults()
    {
        var codec = Codec(CodecApiOperations.ProductsAsync, ServerFormat.Json);
        const string json = """[{ "ID": "7", "name": "Lamp", "unknown": { "a": [1, 2] }, "sku_code": null, "price": "12.5", "shade": 1 }]""";

        var read = Assert.Single(codec.Deserialize(Encoding.UTF8.GetBytes(json))!);
        var expected = Assert.Single(JsonSerializer.Deserialize<List<Product>>(json, Web)!);

        Assert.Equal((expected.Id, expected.Name, expected.Sku, expected.Price, expected.Shade), (read.Id, read.Name, read.Sku, read.Price, read.Shade));
    }

    [Fact]
    public void MessagePack_writes_objects_as_arrays_of_their_properties()
    {
        var codec = Codec(CodecApiOperations.ProductsAsync, ServerFormat.MessagePack);

        var bytes = codec.Serialize([new Product { Id = 1, Name = "A", Price = 0, Sku = null, Shade = Shade.Dark }]);

        // [["0", nil, 1, 1, "A"]]: in System.Text.Json's order (derived type first), decimal as a string, no [JsonIgnore].
        Assert.Equal(new byte[] { 0x91, 0x95, 0xA1, (byte)'0', 0xC0, 0x01, 0x01, 0xA1, (byte)'A' }, bytes);
    }

    [Theory]
    [InlineData(ServerFormat.Json, "")]
    [InlineData(ServerFormat.Json, "[")]
    [InlineData(ServerFormat.Json, "[] []")]
    [InlineData(ServerFormat.Json, """[{"id": 1.5}]""")]
    [InlineData(ServerFormat.Json, """[{"id": "x"}]""")]
    [InlineData(ServerFormat.Json, """[{"shade": "Purple"}]""")]
    [InlineData(ServerFormat.Json, """{"id": 1}""")]
    [InlineData(ServerFormat.MessagePack, "")]
    [InlineData(ServerFormat.MessagePack, "91")]
    [InlineData(ServerFormat.MessagePack, "90C0")]
    [InlineData(ServerFormat.MessagePack, "9195")]
    [InlineData(ServerFormat.MessagePack, "919501A1")]
    [InlineData(ServerFormat.MessagePack, "91DDFFFFFFFF")]
    [InlineData(ServerFormat.MessagePack, "DDFFFFFFFF")]
    [InlineData(ServerFormat.MessagePack, "91C1")]
    [InlineData(ServerFormat.MessagePack, "A3414243")]
    public void Malformed_input_is_a_FormatException(ServerFormat format, string input)
    {
        var codec = Codec(CodecApiOperations.ProductsAsync, format);
        var bytes = format == ServerFormat.MessagePack ? Convert.FromHexString(input) : Encoding.UTF8.GetBytes(input);

        Assert.Throws<FormatException>(() => codec.Deserialize(bytes));
    }

    [Theory]
    [InlineData(ServerFormat.Json)]
    [InlineData(ServerFormat.MessagePack)]
    public void Deep_nesting_is_rejected(ServerFormat format)
    {
        // The nesting is in a property the reader does not know, so it is skipped: skipping is limited too.
        var codec = Codec(CodecApiOperations.ProductsAsync, format);
        var bytes = format == ServerFormat.MessagePack
            ? Convert.FromHexString("9196A130C00101A141").Concat(Enumerable.Repeat((byte)0x91, 1000)).Append((byte)0xC0).ToArray()
            : Encoding.UTF8.GetBytes("""[{"extra": """ + new string('[', 1000) + new string(']', 1000) + "}]");

        Assert.Throws<FormatException>(() => codec.Deserialize(bytes));
    }

    private static void AssertSame(Everything expected, Everything actual)
    {
        Assert.Equal(JsonSerializer.Serialize(expected with { Child = null }, Web), JsonSerializer.Serialize(actual with { Child = null }, Web));
    }
}
