using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OrchardCore.Environment.Shell;
using OrchardCore.Modules;
using OrchardCore.Try.Services;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace TryOrchardCore.Web;

public sealed class WeeklyTenantCleanupService(
    IShellHost shellHost,
    ILogger<WeeklyTenantCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            var nextRun = now.Date.AddDays((7 - (int)now.DayOfWeek) % 7).AddHours(23).AddMinutes(59);
            if (nextRun <= now)
            {
                nextRun = nextRun.AddDays(7);
            }

            await Task.Delay(nextRun - now, stoppingToken);
            try
            {
                await shellHost.InitializeAsync();
                if (!shellHost.TryGetSettings(ShellSettings.DefaultShellName, out var settings) || !settings.IsRunning())
                {
                    continue;
                }

                var scope = await shellHost.GetScopeAsync(settings);
                await scope.UsingAsync(async shellScope =>
                {
                    // This service is available only when the Try module is enabled on Default.
                    var cleanup = shellScope.ServiceProvider.GetService<DemoTenantCleanup>();
                    if (cleanup != null)
                    {
                        await cleanup.RemoveTenantsAsync(stoppingToken);
                    }
                });
            }
            catch (Exception ex) when (!ex.IsFatal() && !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Weekly demo tenant cleanup failed");
            }
        }
    }
}
