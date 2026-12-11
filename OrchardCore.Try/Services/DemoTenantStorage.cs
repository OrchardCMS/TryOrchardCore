using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using OrchardCore.Environment.Shell;
using OrchardCore.Locking;
using OrchardCore.Locking.Distributed;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OrchardCore.Try.Services;

public sealed partial class DemoTenantStorage(
    IShellHost shellHost,
    IShellSettingsManager settingsManager,
    IDistributedLock distributedLock,
    IOptions<ShellOptions> options,
    IWebHostEnvironment environment)
{
    // Both configured roots receive exactly one child segment. Also exclude Windows device names.
    [GeneratedRegex(@"\A(?!(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\z)\w{1,255}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TenantNameRegex();

    public static bool IsValidName(string name) =>
        !string.IsNullOrEmpty(name) &&
        !string.Equals(name, ShellSettings.DefaultShellName, StringComparison.OrdinalIgnoreCase) &&
        TenantNameRegex().IsMatch(name);

    public Task<ILocker> LockAsync(string name) =>
        distributedLock.AcquireLockAsync("DemoTenant:" + name.ToUpperInvariant(), TimeSpan.FromMinutes(30));

    public async Task<bool> IsRegisteredAsync(string name) =>
        shellHost.TryGetSettings(name, out _) ||
        (await settingsManager.LoadSettingsNamesAsync()).Contains(name, StringComparer.OrdinalIgnoreCase);

    public bool HasFiles(string name, bool removing = false)
    {
        if (!IsValidName(name))
        {
            throw new InvalidOperationException("The tenant name must be a valid demo site directory name.");
        }

        var sitePath = Path.Combine(options.Value.ShellsApplicationDataPath, options.Value.ShellsContainerName, name);
        var siteExists = EntryExists(sitePath, removing);
        var webRootExists = EntryExists(Path.Combine(environment.WebRootPath, name), removing);

        return siteExists || webRootExists;
    }

    private static bool EntryExists(string path, bool removing)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (removing && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            {
                throw new IOException($"Expected a regular directory at '{path}'.");
            }

            return true;
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
