using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NCrontab;
using OrchardCore.Environment.Shell;
using OrchardCore.Environment.Shell.Removing;
using OrchardCore.Locking.Distributed;
using OrchardCore.Modules;
using OrchardCore.Try.Services;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TryOrchardCore.Web;

public sealed class WeeklyTenantCleanupService(IShellHost host, ILogger<WeeklyTenantCleanupService> logger) : BackgroundService
{
    private static readonly CrontabSchedule Schedule = CrontabSchedule.Parse("59 23 * * 0");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;

            await Task.Delay(Schedule.GetNextOccurrence(now) - now, stoppingToken);

            try
            {
                await host.InitializeAsync();

                var scope = await host.GetScopeAsync(ShellSettings.DefaultShellName);

                await scope.UsingAsync(shell => RemoveTenantsAsync(shell.ServiceProvider, stoppingToken));
            }
            catch (Exception ex) when (!ex.IsFatal() && !stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Weekly demo tenant cleanup failed");
            }
        }
    }

    internal async Task RemoveTenantsAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var storage = services.GetService<DemoTenantStorage>();
        if (storage == null) // The Try module is not enabled.
        {
            return;
        }

        var distributedLock = services.GetRequiredService<IDistributedLock>();
        var (sweepLock, acquired) = await distributedLock.TryAcquireLockAsync("DemoTenantCleanup", TimeSpan.FromSeconds(1), TimeSpan.FromHours(6));
        if (!acquired)
        {
            return;
        }

        await using var sweep = sweepLock;

        var manager = services.GetRequiredService<IShellRemovalManager>();
        // Keep the original tenant identity and, for retries, the settings actually passed to Orchard for removal.
        var pending = host.GetAllSettings().Where(site => DemoTenantStorage.IsValidName(site.Name))
            .ToDictionary(site => site, _ => (ShellSettings)null);

        for (var attempt = 0; attempt < 3 && pending.Count > 0; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);
            }

            foreach (var (original, attempted) in pending.ToArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await TryRemoveTenantAsync(original, attempted))
                    {
                        pending.Remove(original);
                    }
                }
                catch (Exception ex) when (!ex.IsFatal() && !cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Could not remove demo tenant {Tenant}", original.Name);
                }
            }
        }

        if (pending.Count > 0)
        {
            logger.LogError("Weekly cleanup left {Count} demo tenants pending", pending.Count);
        }

        async Task<bool> TryRemoveTenantAsync(ShellSettings original, ShellSettings lastAttempt)
        {
            var name = original.Name;
            await using var tenantLock = await storage.LockAsync(name);
            var hasFiles = storage.HasFiles(name, removing: true);
            var localOnly = !host.TryGetSettings(name, out var current);
            if (localOnly)
            {
                // Orchard can unregister the tenant while a locked file remains on disk.
                if (lastAttempt == null || !hasFiles || await storage.IsRegisteredAsync(name))
                {
                    return true;
                }

                current = lastAttempt;
            }
            else if (!ReferenceEquals(original, current) && (original.TenantId == null || original.TenantId != current.TenantId))
            {
                return true; // A newer signup owns the name.
            }

            if (current.IsRunning())
            {
                await host.UpdateShellSettingsAsync(current.AsDisabled());

                current = host.GetSettings(name);
            }

            pending[original] = current;

            var result = await manager.RemoveAsync(current, localOnly);

            if (!result.Success)
            {
                logger.LogWarning("Could not remove demo tenant {Tenant}: {Reason}", name, result.ErrorMessage);
            }

            return result.Success && !storage.HasFiles(name, removing: true);
        }
    }
}
