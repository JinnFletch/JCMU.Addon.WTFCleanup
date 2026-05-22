using System.Text.Json;
using JinnDev.JCMU.SDK.Interfaces;
using JinnDev.Utilities.Monad;

namespace JinnDev.JCMU.Addon.WTFCleanup.Services;

internal class ProfileWizardHelper(IHostServices services)
{
    /// <summary>
    /// Prompts the user for a JSON array of strings. Loops until valid JSON is provided or cancelled.
    /// </summary>
    public async Task<Maybe<List<string>>> PromptForListAsync(string propertyName, string helpText, List<string>? currentValue = null)
    {
        while (true)
        {
            services.UI.WriteLine();
            services.UI.WriteLine($"Enter a JSON Array for {propertyName}, such as: [\"item1\", \"item2\"]", ConsoleColor.White);
            services.UI.WriteLine(helpText, ConsoleColor.Gray);

            if (currentValue != null)
            {
                string currentJson = JsonSerializer.Serialize(currentValue);
                services.UI.WriteLine($"Current Value: {currentJson}", ConsoleColor.DarkGray);
            }

            var promptResult = await services.PromptUserAsync("> ")
                .OrElseAsync(x => Task.FromResult(Maybe.None<string>("Prompt cancelled.")))
                .BindAsync((string input) =>
                {
                    if (string.IsNullOrWhiteSpace(input))
                    {
                        if (currentValue != null) return currentValue; // User pressed Enter to keep current value
                        return Maybe.None<List<string>>(new Exception("Input cannot be empty for a new profile. Please try again."));
                    }

                    return Maybe.Try(() =>
                    {
                        var list = JsonSerializer.Deserialize<List<string>>(input);
                        if (list is null) 
                            return Maybe.None<List<string>>(new Exception("Invalid format. Please ensure it looks like [\"item1\", \"item2\"] and try again."));
                        return list;
                    });
                })
                .ConfigureAwait(false);

            if (promptResult.IsExceptionState) services.UI.WriteLine(promptResult.Message, ConsoleColor.Red);
            else return promptResult;
        }
    }

    /// <summary>
    /// Prompts the user for a standard string (like Profile Name or Git Trunk).
    /// </summary>
    public async Task<Maybe<string>> PromptForStringAsync(string propertyName, string helpText, string? currentValue = null)
    {
        while (true)
        {
            services.UI.WriteLine();
            services.UI.WriteLine($"Enter a value for {propertyName}:", ConsoleColor.White);
            services.UI.WriteLine(helpText, ConsoleColor.Gray);

            if (currentValue != null)
            {
                services.UI.WriteLine($"Current Value: {currentValue}", ConsoleColor.DarkGray);
            }

            var promptResult = await services.PromptUserAsync("> ")
                .OrElseAsync(x => Task.FromResult(Maybe.None<string>("Prompt cancelled.")))
                .BindAsync(input =>
                {
                    if (string.IsNullOrWhiteSpace(input))
                    {
                        if (currentValue != null) return currentValue; // User pressed Enter to keep current value
                        return Maybe.None<string>(new Exception("Input cannot be empty. Please try again."));
                    }

                    return input;
                })
                .ConfigureAwait(false);

            if (promptResult.IsExceptionState) services.UI.WriteLine(promptResult.Message, ConsoleColor.Red);
            else return promptResult;
        }
    }
}