using OrderFlow.Domain.Orders;

namespace OrderFlow.UnitTests;

public class IdempotencyHashTests
{
    [Fact]
    public void Same_payload_gives_same_hash()
    {
        Assert.Equal(IdempotencyHash.Compute("AAPL", 2.5m), IdempotencyHash.Compute("AAPL", 2.5m));
    }

    [Fact]
    public void Ticker_case_whitespace_and_trailing_zeros_do_not_change_the_hash()
    {
        var canonical = IdempotencyHash.Compute("AAPL", 2.5m);

        Assert.Equal(canonical, IdempotencyHash.Compute(" aapl ", 2.500000m));
    }

    [Fact]
    public void Different_ticker_gives_different_hash()
    {
        Assert.NotEqual(IdempotencyHash.Compute("AAPL", 2.5m), IdempotencyHash.Compute("MSFT", 2.5m));
    }

    [Fact]
    public void Different_quantity_gives_different_hash()
    {
        Assert.NotEqual(IdempotencyHash.Compute("AAPL", 2.5m), IdempotencyHash.Compute("AAPL", 2.500001m));
    }

    [Fact]
    public void Hash_is_lowercase_sha256_hex()
    {
        var hash = IdempotencyHash.Compute("AAPL", 2.5m);

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void Hash_is_stable_across_runs()
    {
        // sha256("AAPL|2.5"): mudar a forma canônica quebraria o replay de chaves já gravadas.
        Assert.Equal(
            "82a15788739095afc5fa27dfe62367493d7a3a8eeedee62e6300e7a6a2d497e0",
            IdempotencyHash.Compute("AAPL", 2.5m));
    }
}
