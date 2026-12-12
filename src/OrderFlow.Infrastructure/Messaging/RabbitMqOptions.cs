namespace OrderFlow.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public string ClientName { get; set; } = "orderflow";

    /// <summary>Quantas entregas o consumidor processa ao mesmo tempo.</summary>
    public ushort ConsumerConcurrency { get; set; } = 4;
}
