using p3ppc.progressiveAnalyze.Configuration;
using Reloaded.Memory.SigScan.ReloadedII.Interfaces;
using Reloaded.Mod.Interfaces;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace p3ppc.progressiveAnalyze;

internal static unsafe class Utils
{
    private const string LogPrefix = "[Progressive Analyze]";

    private static ILogger _logger = null!;
    private static Config _config = null!;
    private static IStartupScanner _startupScanner = null!;

    internal static nint BaseAddress { get; private set; }

    internal static bool Initialise(ILogger logger, Config config, IModLoader modLoader)
    {
        _logger = logger;
        _config = config;

        using var thisProcess = Process.GetCurrentProcess();
        BaseAddress = thisProcess.MainModule!.BaseAddress;

        var startupScannerController = modLoader.GetController<IStartupScanner>();
        if (startupScannerController == null || !startupScannerController.TryGetTarget(out var startupScanner) || startupScanner == null)
        {
            LogError("Reloaded SigScan is not ready, so the mod stopped.");
            return false;
        }

        _startupScanner = startupScanner;
        return true;
    }

    internal static void UpdateConfig(Config config) => _config = config;

    internal static void Log(string message) => _logger.WriteLine($"{LogPrefix} {message}");

    internal static void LogDebug(string message)
    {
        if (_config.DebugEnabled)
        {
            _logger.WriteLine($"{LogPrefix} {message}");
        }
    }

    internal static void LogError(string message, Exception exception) => _logger.WriteLine($"{LogPrefix} ERROR: {message}: {exception.Message}", System.Drawing.Color.Red);

    internal static void LogError(string message) => _logger.WriteLine($"{LogPrefix} ERROR: {message}", System.Drawing.Color.Red);

    internal static void SigScan(string pattern, string name, Action<nint> action)
    {
        _startupScanner.AddMainModuleScan(pattern, result =>
        {
            if (!result.Found)
            {
                LogError($"Unable to find {name}; the mod stays inactive.");
                return;
            }

            try
            {
                action(result.Offset + BaseAddress);
            }
            catch (Exception ex)
            {
                LogError($"Failed to initialise {name}", ex);
            }
        });
    }

    internal static nint GetCallTarget(nint callAddress)
    {
        if (*(byte*)callAddress != 0xE8)
        {
            throw new InvalidOperationException($"expected a call at 0x{callAddress:X}");
        }

        return callAddress + 5 + *(int*)(callAddress + 1);
    }

    internal static nuint GetGlobalAddress(nint ptrAddress)
    {
        return (nuint)(*(int*)ptrAddress + ptrAddress + 4);
    }
}
