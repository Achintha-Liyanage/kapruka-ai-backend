using KaprukaAgent.Application.Interfaces;
using KaprukaAgent.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace KaprukaAgent.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.AddHttpClient("KaprukaMcp", client =>
        {
            // The actual timeout will be managed inside the client,
            // but we configure the HttpClient here as well
            client.Timeout = TimeSpan.FromSeconds(60);
        });

        services.AddSingleton<IKaprukaMcpClient, KaprukaMcpClient>(sp =>
        {
            var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
            var httpClient = httpClientFactory.CreateClient("KaprukaMcp");
            var configuration = sp.GetRequiredService<IConfiguration>();
            var logger = sp.GetRequiredService<ILogger<KaprukaMcpClient>>();
            
            return new KaprukaMcpClient(httpClient, configuration, logger);
        });

        services.AddHttpClient<IGeminiChatService, GeminiChatService>();

        return services;
    }
}
