using MongoDB.Bson;
using MongoDB.Driver;

namespace OrderFlow.Infrastructure.Portfolio;

public enum ApplyResult
{
    Applied,

    /// <summary>O evento já estava em appliedEvents: nada mudou.</summary>
    Duplicate,
}

/// <param name="EventId">Id da mensagem order.executed (o message id do outbox).</param>
public sealed record PositionDelta(string EventId, string ClientId, string Ticker, decimal Quantity, decimal TotalCostBrl);

/// <summary>
/// Read model (CQRS) da carteira no Mongo. A fonte da verdade continua sendo o MySQL: a projeção é eventualmente
/// consistente e pode ser reconstruída a partir das ordens EXECUTED.
///
/// Cada atualização é um único updateOne atômico filtrado por appliedEvents: {$ne: eventId}, com $inc na posição
/// e $push limitado por $slice na lista de eventos aplicados. Um evento repetido não casa com o filtro e não muda nada.
/// </summary>
public sealed class PortfolioStore(IMongoDatabase database, TimeProvider clock)
{
    public const string CollectionName = "portfolios";
    public const int AppliedEventsWindow = 100;
    private const int DuplicateKeyCode = 11000;
    private const int MaxRaceRetries = 3;

    private IMongoCollection<BsonDocument> Raw => database.GetCollection<BsonDocument>(CollectionName);
    private IMongoCollection<PortfolioDocument> Typed => database.GetCollection<PortfolioDocument>(CollectionName);

    public async Task<ApplyResult> ApplyAsync(PositionDelta delta, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= MaxRaceRetries; attempt++)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var pushEvent = new BsonDocument("$each", new BsonArray { delta.EventId }).Add("$slice", -AppliedEventsWindow);

            // 1) A posição já existe: incrementa no lugar ($ é o elemento que casou com positions.ticker).
            var increment = await Raw.UpdateOneAsync(
                new BsonDocument
                {
                    { "_id", delta.ClientId },
                    { "appliedEvents", new BsonDocument("$ne", delta.EventId) },
                    { "positions.ticker", delta.Ticker },
                },
                new BsonDocument
                {
                    {
                        "$inc", new BsonDocument
                        {
                            { "positions.$.quantity", new Decimal128(delta.Quantity) },
                            { "positions.$.totalCostBrl", new Decimal128(delta.TotalCostBrl) },
                        }
                    },
                    { "$push", new BsonDocument("appliedEvents", pushEvent) },
                    { "$set", new BsonDocument("updatedAt", now) },
                },
                cancellationToken: ct);

            if (increment.MatchedCount == 1)
            {
                return ApplyResult.Applied;
            }

            // 2) Posição nova (ou carteira nova, via upsert).
            try
            {
                var insert = await Raw.UpdateOneAsync(
                    new BsonDocument
                    {
                        { "_id", delta.ClientId },
                        { "appliedEvents", new BsonDocument("$ne", delta.EventId) },
                        { "positions.ticker", new BsonDocument("$ne", delta.Ticker) },
                    },
                    new BsonDocument
                    {
                        {
                            "$push", new BsonDocument
                            {
                                {
                                    "positions", new BsonDocument
                                    {
                                        { "ticker", delta.Ticker },
                                        { "quantity", new Decimal128(delta.Quantity) },
                                        { "totalCostBrl", new Decimal128(delta.TotalCostBrl) },
                                    }
                                },
                                { "appliedEvents", pushEvent },
                            }
                        },
                        { "$set", new BsonDocument("updatedAt", now) },
                    },
                    new UpdateOptions { IsUpsert = true },
                    ct);

                if (insert.MatchedCount == 1 || insert.UpsertedId is not null)
                {
                    return ApplyResult.Applied;
                }
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Code == DuplicateKeyCode)
            {
                // O documento existe, mas o filtro não casou: o evento já foi aplicado, ou outra entrega
                // criou a posição entre os passos 1 e 2. A checagem abaixo decide qual dos dois.
            }

            var alreadyApplied = await Raw.CountDocumentsAsync(
                new BsonDocument { { "_id", delta.ClientId }, { "appliedEvents", delta.EventId } },
                cancellationToken: ct);
            if (alreadyApplied > 0)
            {
                return ApplyResult.Duplicate;
            }
        }

        throw new InvalidOperationException(
            $"Could not apply event {delta.EventId} to portfolio {delta.ClientId} after {MaxRaceRetries} attempts.");
    }

    public async Task<PortfolioDocument?> GetAsync(string clientId, CancellationToken ct) =>
        await Typed.Find(p => p.ClientId == clientId).FirstOrDefaultAsync(ct);

    public async Task PingAsync(CancellationToken ct) =>
        await database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: ct);
}
