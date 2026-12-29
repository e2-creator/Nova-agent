using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Nova.App.ViewModels;
using Nova.App.Views;
using Nova.Core.Interfaces;
using Nova.Core.Models;
using Nova.Core.Planning;
using Nova.Core.Storage;
using Nova.Providers;
using Nova.Tools;

namespace Nova.App;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        Services = services.BuildServiceProvider();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = Services.GetRequiredService<MainWindowViewModel>()
            };
        }

        var config = Services.GetRequiredService<IConfigStore>().Load();
        if (config.ProviderMode != ProviderMode.Cloud)
        {
            var http = Services.GetRequiredService<HttpClient>();
            _ = Task.Run(() => OpenAiCompatibleProvider.WarmUpLocalModelAsync(http, config));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ISessionStore, JsonSessionStore>();
        services.AddSingleton<IConfigStore, JsonConfigStore>();
        services.AddNovaProviders();
        services.AddNovaTools();
        services.AddSingleton<AgentOrchestrator>();

        services.AddSingleton<AutopilotViewModel>();
        services.AddSingleton<WorkspaceViewModel>();
        services.AddSingleton<ActivityDrawerViewModel>();
        services.AddSingleton<PreferencesViewModel>();
        services.AddSingleton<CommandPaletteViewModel>();
        services.AddSingleton<MainWindowViewModel>();
    }
}
