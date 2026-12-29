using Microsoft.Extensions.DependencyInjection;
using Nova.Core.Interfaces;

namespace Nova.Providers;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddNovaProviders(this IServiceCollection services)
    {
        services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(120) });
        services.AddSingleton(sp => new OpenAiCompatibleProvider(sp.GetRequiredService<HttpClient>(), isCloudOpenAi: false));
        services.AddSingleton<GeminiProvider>();
        services.AddSingleton<ILlmProvider>(sp =>
        {
            var http = sp.GetRequiredService<HttpClient>();
            var local = new OpenAiCompatibleProvider(http, isCloudOpenAi: false);
            var openAi = new OpenAiCompatibleProvider(http, isCloudOpenAi: true);
            var gemini = sp.GetRequiredService<GeminiProvider>();
            return new HybridRouterProvider(local, openAi, gemini);
        });
        return services;
    }
}
