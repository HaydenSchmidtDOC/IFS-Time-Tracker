using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TimeTracker.App.Services;
using TimeTracker.Core;
using TimeTracker.Core.Timesheet;

namespace TimeTracker.App.Hosting;

/// <summary>Composition root (ADR 0003). Paths, store and settings are resolved first by App
/// (the data folder can be overridden from settings), then everything else comes from here.</summary>
public static class AppHost
{
    public static IHost Build(AppPaths paths, JsonStore store, Settings settings, Dispatcher dispatcher)
    {
        // Empty builder: no appsettings/env/command-line config sources to load at startup.
        var b = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        b.Logging.AddProvider(new FileLoggerProvider(paths.DataFolder));

        var s = b.Services;
        s.AddSingleton(paths).AddSingleton(store).AddSingleton(settings);
        s.AddSingleton<IUiDispatcher>(new WpfUiDispatcher(dispatcher));
        s.AddSingleton<ITickSource, DispatcherTickSource>();
        s.AddSingleton<CsvLog>();
        s.AddSingleton(sp => new TrackerService(store, sp.GetRequiredService<CsvLog>()));
        s.AddSingleton<IfsExporter>();
        s.AddSingleton<TimesheetEditor>(sp => new TimesheetEditor(sp.GetRequiredService<CsvLog>()));
        s.AddSingleton(sp =>
        {
            var tracker = sp.GetRequiredService<TrackerService>();
            return new AiSessionService(paths, () => settings, () => tracker.IsRunning ? tracker.Active : null);
        });
        s.AddSingleton<UpdateService>();
        s.AddSingleton<ThemeService>();
        s.AddSingleton<PromptService>();
        return b.Build();
    }
}
