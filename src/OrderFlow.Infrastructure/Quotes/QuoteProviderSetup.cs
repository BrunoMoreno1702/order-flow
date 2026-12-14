using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using OrderFlow.Domain.Quotes;
using Polly;

namespace OrderFlow.Infrastructure.Quotes;

public static class QuoteProviderSetup
{
    public const string FinnhubApiKeyVariable = "FINNHUB_API_KEY";
    public const string AwesomeApiKeyVariable = "AWESOMEAPI_API_KEY";

    /// <summary>Timeout base de uma tentativa HTTP. A latência simulada é somada a ele.</summary>
    public static readonly TimeSpan BaseAttemptTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Com FINNHUB_API_KEY definida usa Finnhub e AwesomeAPI; sem a chave, usa o Fake.</summary>
    public static bool UsesRealProvider(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration[FinnhubApiKeyVariable]);

    public static IServiceCollection AddQuoteProvider(this IServiceCollection services, IConfiguration configuration)
    {
        var fakeOptions = FakeQuoteOptions.FromConfiguration(configuration);
        services.AddSingleton(fakeOptions);
        services.AddSingleton<FakeQuoteState>();
        services.AddSingleton(QuoteFreshnessPolicy.Default);

        if (UsesRealProvider(configuration))
        {
            AddRealProvider(services, configuration);
            return services;
        }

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

    private static void AddRealProvider(IServiceCollection services, IConfiguration configuration)
    {
        var finnhubKey = configuration[FinnhubApiKeyVariable]!;
        var awesomeKey = configuration[AwesomeApiKeyVariable];

        services.AddMemoryCache();

        // Handler padrão: timeout total e por tentativa, retry exponencial com jitter e circuit breaker.
        services
            .AddHttpClient<FinnhubClient>(client =>
            {
                client.BaseAddress = new Uri("https://finnhub.io/api/v1/");
                client.DefaultRequestHeaders.Add("X-Finnhub-Token", finnhubKey);
            })
            .AddStandardResilienceHandler();

        services
            .AddHttpClient<AwesomeApiClient>(client =>
            {
                client.BaseAddress = new Uri("https://economia.awesomeapi.com.br/");
                if (!string.IsNullOrWhiteSpace(awesomeKey))
                {
                    client.DefaultRequestHeaders.Add("x-api-key", awesomeKey);
                }
            })
            .AddStandardResilienceHandler();

        services.AddTransient<IQuoteProvider, RealQuoteProvider>();
    }
}
