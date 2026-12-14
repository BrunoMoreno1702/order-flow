using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace OrderFlow.Infrastructure.Portfolio;

/// <summary>Documento da collection portfolios: um por cliente, com _id = clientId.</summary>
[BsonIgnoreExtraElements]
public sealed class PortfolioDocument
{
    [BsonId]
    public string ClientId { get; set; } = string.Empty;

    [BsonElement("positions")]
    public List<PositionDocument> Positions { get; set; } = [];

    /// <summary>Ids dos últimos eventos aplicados (no máximo <see cref="PortfolioStore.AppliedEventsWindow"/>).</summary>
    [BsonElement("appliedEvents")]
    public List<string> AppliedEvents { get; set; } = [];

    [BsonElement("updatedAt")]
    public DateTime UpdatedAt { get; set; }
}

[BsonIgnoreExtraElements]
public sealed class PositionDocument
{
    [BsonElement("ticker")]
    public string Ticker { get; set; } = string.Empty;

    [BsonElement("quantity")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Quantity { get; set; }

    [BsonElement("totalCostBrl")]
    [BsonRepresentation(BsonType.Decimal128)]
    public decimal TotalCostBrl { get; set; }
}
