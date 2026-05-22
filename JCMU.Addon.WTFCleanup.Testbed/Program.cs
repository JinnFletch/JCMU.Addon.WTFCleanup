using JinnDev.JCMU.Addon.WTFCleanup;
using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.JCMU.SDK.Models;
using JinnDev.Utilities.Monad;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;


string? target = null;

while (string.IsNullOrWhiteSpace(target))
{
    Console.WriteLine("Enter your target directory to test:");
    target = Console.ReadLine();
}

ILoggerFactory loggerFactory = LoggerFactory.Create(builder =>
{
    builder.AddConsole();
});

var context = new ActionContext
{
    HostServices = new HostServices("JCMU.Addon.WTFCleanup", loggerFactory),
    TargetDirectory = target
};

var addon = new WtfCleanupAddon();
var result = await addon.ExecuteAsync(context).ConfigureAwait(false);

Console.WriteLine(result.Message);
Console.WriteLine();
Console.WriteLine("Press the any key to close");
Console.ReadLine();











[SupportedOSPlatform("windows")]
public partial class HostServices : IHostServices
{
    public IPluginLogger Logger { get; }
    public IAddonSettings Settings { get; }
    public IHostUI UI { get; }

    public HostServices(string addonId, ILoggerFactory loggerFactory)
    {
        var coreLogger = loggerFactory.CreateLogger("JCMU.PluginRuntime");
        Logger = new HostLogger(addonId, coreLogger);
        Settings = new AddonSettings(addonId);
        UI = new HostUI();
    }

    public Task<Maybe<string>> PromptUserAsync(string message)
    {
        return Maybe.TryAsync<string>(() =>
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write($"{message} ");
            Console.ResetColor();

            var input = Console.ReadLine();

            if (string.IsNullOrWhiteSpace(input))
            {
                return Task.FromResult(Maybe.None<string>("User provided empty input."));
            }

            return Task.FromResult(Maybe.Some(input));
        });
    }
}



public class HostUI : IHostUI
{
    public Maybe Write(string text, ConsoleColor? color = null) =>
        ExecuteWithColor(() => Console.Write(text), color);

    public Maybe WriteLine(string text = "", ConsoleColor? color = null) =>
        ExecuteWithColor(() => Console.WriteLine(text), color);

    private static Maybe ExecuteWithColor(Action action, ConsoleColor? color)
    {
        return Maybe.Try(() =>
        {
            if (!color.HasValue)
            {
                action();
                return;
            }

            var previousColor = Console.ForegroundColor;
            Console.ForegroundColor = color.Value;
            try
            {
                action();
            }
            finally
            {
                // Guarantee color is reset even if the string write fails somehow
                Console.ForegroundColor = previousColor;
            }
        });
    }
}

public class HostLogger : IPluginLogger
{
    private readonly string _addonPrefix;
    private readonly ILogger _logger;

    public HostLogger(string addonId, ILogger logger)
    {
        _addonPrefix = $"[{addonId}]";
        _logger = logger;
    }

    public Maybe LogInfo(string message)
    {
        return Maybe.Try(() =>
        {
            _logger.LogInformation("{Message}", message);
        });
    }

    public Maybe LogWarning(string message)
    {
        return Maybe.Try(() =>
        {
            _logger.LogWarning("{AddonPrefix} {Message}", _addonPrefix, message);
        });
    }

    public Maybe LogError(string message, Exception? ex = null)
    {
        return Maybe.Try(() =>
        {
            if (ex == null)
            {
                _logger.LogError("{AddonPrefix} {Message}", _addonPrefix, message);
            }
            else
            {
                _logger.LogError(ex, "{AddonPrefix} {Message}", _addonPrefix, message);
            }
        });
    }
}


[SupportedOSPlatform("windows")]
public class AddonSettings : IAddonSettings
{
    private readonly string _configFilePath;
    private readonly SemaphoreSlim _fileLock = new(1, 1);

    // We use a specific entropy to add a slight extra layer of obfuscation
    private readonly byte[] _entropy = Encoding.UTF8.GetBytes("JCMU_Addon_Secret_Salt");

    public AddonSettings(string addonId)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _configFilePath = Path.Combine(localAppData, "JCMU", "Configs", $"{addonId}.json");
    }

    public Task<Maybe<T>> GetValueAsync<T>(string key)
    {
        return LoadSettingsAsync().BindAsync(settings =>
        {
            if (!settings.Values.TryGetValue(key, out var jsonElement))
                return Task.FromResult(Maybe<T>.None($"Setting '{key}' not found."));

            try
            {
                var value = jsonElement.Deserialize<T>();
                return Task.FromResult(value != null
                    ? Maybe<T>.Some(value)
                    : Maybe<T>.None($"Setting '{key}' was found but deserialized to null."));
            }
            catch (Exception ex)
            {
                return Task.FromResult(Maybe<T>.None($"Failed to deserialize setting '{key}' to type {typeof(T).Name}: {ex.Message}"));
            }
        });
    }

    public Task<Maybe> SetValueAsync<T>(string key, T value)
    {
        return LoadSettingsAsync().BindAsync(settings =>
        {
            var jsonElement = JsonSerializer.SerializeToElement(value);
            settings.Values[key] = jsonElement;
            return SaveSettingsAsync(settings);
        });
    }

    public Task<Maybe<string>> GetSecretAsync(string key)
    {
        return LoadSettingsAsync().BindAsync(settings => Maybe.Try(() =>
        {
            if (!settings.Secrets.TryGetValue(key, out var encryptedBase64))
                return Maybe<string>.None($"Secret '{key}' not found.");

            var encryptedBytes = Convert.FromBase64String(encryptedBase64);

            // DPAPI Decryption: Will fail if a different Windows User tries to decrypt it
            var decryptedBytes = ProtectedData.Unprotect(encryptedBytes, _entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(decryptedBytes);
        }));
    }

    public Task<Maybe> SetSecretAsync(string key, string value)
    {
        return LoadSettingsAsync().BindAsync(settings => Maybe.TryAsync(async () =>
        {
            var plaintextBytes = Encoding.UTF8.GetBytes(value);

            // DPAPI Encryption: Tied directly to the logged-in Windows User Profile
            var encryptedBytes = ProtectedData.Protect(plaintextBytes, _entropy, DataProtectionScope.CurrentUser);
            var encryptedBase64 = Convert.ToBase64String(encryptedBytes);

            settings.Secrets[key] = encryptedBase64;

            return await SaveSettingsAsync(settings).ConfigureAwait(false);
        }));
    }

    // --- Private IO & State Handling ---

    private Task<Maybe<SettingsStore>> LoadSettingsAsync()
    {
        return Maybe.TryAsync(async () =>
        {
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!File.Exists(_configFilePath))
                    return Maybe<SettingsStore>.Some(new SettingsStore());

                var json = await File.ReadAllTextAsync(_configFilePath).ConfigureAwait(false);
                var store = JsonSerializer.Deserialize<SettingsStore>(json) ?? new SettingsStore();
                return Maybe<SettingsStore>.Some(store);
            }
            finally
            {
                _fileLock.Release();
            }
        });
    }

    private Task<Maybe> SaveSettingsAsync(SettingsStore store)
    {
        return Maybe.TryAsync(async () =>
        {
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_configFilePath)!);
                var json = JsonSerializer.Serialize(store, new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(_configFilePath, json).ConfigureAwait(false);
                return Maybe.SUCCESS;
            }
            finally
            {
                _fileLock.Release();
            }
        });
    }

    // DTO for JSON Serialization
    private class SettingsStore
    {
        public Dictionary<string, JsonElement> Values { get; set; } = new();
        public Dictionary<string, string> Secrets { get; set; } = new();
    }
}