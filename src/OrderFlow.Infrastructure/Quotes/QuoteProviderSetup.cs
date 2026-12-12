using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using OrderFlow.Domain.Quotes;
using Polly;

namespace OrderFlow.Infrastructure.Quotes;

public static class QuoteProviderSetup
{
    /// <summary>Timeout base de uma tentativa HTTP. A latência simulada é somada a ele.</summary>
    public static readonly TimeSpan BaseAttemptTimeout = TimeSpan.FromSeconds(2);

    public static IServiceCollection AddQuoteProvider(this IServiceCollection services, IConfiguration configuration)
    {
        var fakeOptions = FakeQuoteOptions.FromConfiguration(configuration);
        services.AddSingleton(fakeOptions);
        services.AddSingleton<FakeQuoteState>();
        services.AddSingleton(QuoteFreshnessPolicy.Default);

        // FAKE_LATENCY_MS simula um provedor lento, não quebrado, então não pode virar timeout.
        var attemptTimeout = BaseAttemptTimeout + TimeSpan.FromMilliseconds(fakeOptions.LatencyMs);

        services
            .AddHttpClient<IQuoteProvider, FakeQuoteProvider>(client => client.BaseAddress = new Uri("http://fake-quotes.local/"))
            .ConfigurePrimaryHttpMessageHandler(sp => new FakeQuoteHandler(
                sp.GetRequiredService<FakeQuoteOptions>(),
                sp.GetRequiredService<FakeQuoteState>(),
                sp.GetRequiredService<TimeProvider>()))
            .AddResilienceHandler("quote-provider", pipeline =>
            {
                // Tempo máximo da chamada inteira, retries incluídos.
                pipeline.AddTimeout(TimeSpan.FromSeconds(30));

                // 2 tentativas extras dentro do processo para timeout, 408, 429, 5xx e erro de conexão.
                pipeline.AddRetry(new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = 2,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true,
                    Delay = TimeSpan.FromMilliseconds(200),
                });

                // Timeout de cada tentativa individual.
                pipeline.AddTimeout(attemptTimeout);
            });

        return services;
    }
}
