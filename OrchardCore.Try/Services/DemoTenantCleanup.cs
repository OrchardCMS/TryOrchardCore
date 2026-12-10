using Microsoft.Extensions.Logging;
using OrchardCore.Environment.Shell;
using OrchardCore.Environment.Shell.Removing;
using OrchardCore.Locking.Distributed;
using OrchardCore.Modules;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace OrchardCore.Try.Services;

public sealed class DemoTenantCleanup(
    IShellHost shellHost,
    IShellRemovalManager removalManager,
    DemoTenantStorage storage,
    IDistributedLock distributedLock,
    ILogger<DemoTenantCleanup> logger)
{
    public async Task RemoveTenantsAsync(CancellationToken cancellationToken)
    {
        var (locker, acquired) = await distributedLock.TryAcquireLockAsync(
            nameof(DemoTenantCleanup), TimeSpan.FromSeconds(1), TimeSpan.FromHours(6));
        if (!acquired)
        {
            return;
        }

        await using var cleanupLock = locker;
        // Snapshot the cutoff once so retries cannot expire sites created after the weekly sweep began.
        var pending = shellHost.GetAllSettings()
            .Where(settings => !string.Equals(settings.Name, ShellSettings.DefaultShellName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var removals = new Dictionary<string, ShellSettings>(StringComparer.OrdinalIgnoreCase);

        logger.LogInformation("Starting weekly cleanup of {Count} demo tenants", pending.Count);
        for (var attempt = 1; pending.Count > 0 && attempt <= 3; attempt++)
        {
            if (attempt > 1)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken);
            }

            var retry = new List<ShellSettings>();
            foreach (var candidate in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!await TryRemoveAsync(candidate, removals))
                    {
                        retry.Add(candidate);
                    }
                }
                catch (Exception ex) when (!ex.IsFatal() && !cancellationToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Failed to remove demo tenant {TenantName}", candidate.Name);
                    retry.Add(candidate);
                }
            }

            pending = retry;
        }

        if (pending.Count > 0)
        {
            logger.LogError("Weekly cleanup could not remove {Count} demo tenants", pending.Count);
        }
        else
        {
            logger.LogInformation("Weekly demo tenant cleanup completed");
        }
    }

    private async Task<bool> TryRemoveAsync(ShellSettings candidate, Dictionary<string, ShellSettings> removals)
    {
        if (!DemoTenantStorage.IsValidName(candidate.Name))
        {
            logger.LogError("Cannot safely resolve the directories of demo tenant {TenantName}", candidate.Name);
            return false;
        }

        await using var locker = await storage.LockAsync(candidate.Name);
        var hasFiles = storage.HasFiles(candidate.Name, removing: true);
        var localFilesOnly = !shellHost.TryGetSettings(candidate.Name, out var current);
        if (localFilesOnly)
        {
            // Orchard removes the registration before the folders. Retry only our own partial removal.
            if (!hasFiles || !removals.TryGetValue(candidate.Name, out current) || await storage.IsRegisteredAsync(candidate.Name))
            {
                return true;
            }
        }
        else if (!IsSameTenant(current, candidate))
        {
            return true;
        }

        if (current.IsRunning())
        {
            await shellHost.UpdateShellSettingsAsync(current.AsDisabled());
            if (!shellHost.TryGetSettings(candidate.Name, out current) || !IsSameTenant(current, candidate))
            {
                return true;
            }
        }

        // Give in-flight setup time to finish. Orchard also refuses removal while active requests drain.
        if (!current.IsRemovable())
        {
            return false;
        }

        removals[candidate.Name] = current;
        var result = await removalManager.RemoveAsync(current, localFilesOnly);
        if (!result.Success)
        {
            logger.LogWarning("Could not remove demo tenant {TenantName}: {Reason}", current.Name, result.ErrorMessage);
            return false;
        }

        // The built-in filesystem handlers log sharing violations without failing the removal.
        if (storage.HasFiles(current.Name, removing: true))
        {
            logger.LogWarning("Demo tenant {TenantName} still has files after removal", current.Name);
            return false;
        }

        removals.Remove(candidate.Name);
        return true;
    }

    private static bool IsSameTenant(ShellSettings current, ShellSettings candidate) =>
        ReferenceEquals(current, candidate) || (candidate.TenantId != null && current.TenantId == candidate.TenantId);
}
