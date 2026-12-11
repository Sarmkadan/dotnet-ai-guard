using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AiGuard;

/// <summary>
/// Dependency injection and pipeline registration helpers for AI Guard.
/// </summary>
public static class AiGuardServiceCollectionExtensions
{
    /// <summary>
    /// Registers the default <see cref="IPromptInjectionDetector"/>, <see cref="IPiiRedactor"/>
    /// and <see cref="AiGuardOptions"/> in the container.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional delegate to tune <see cref="AiGuardOptions"/>.</param>
    /// <returns>A <see cref="AiGuardBuilder"/> for further configuration and chaining.</returns>
    public static AiGuardBuilder AddAiGuard(this IServiceCollection services, Action<AiGuardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var optionsBuilder = services.AddOptions<AiGuardOptions>();
        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        optionsBuilder.ValidateOnStart();
        services.AddSingleton<IValidateOptions<AiGuardOptions>, AiGuardOptionsValidator>();
        services.TryAddSingleton<IPromptInjectionDetector, RuleBasedPromptInjectionDetector>();
        services.TryAddSingleton<IPiiRedactor, RegexPiiRedactor>();
        return new AiGuardBuilder(services);
    }

    /// <summary>
    /// Registers AI Guard and binds <see cref="AiGuardOptions"/> from the given configuration section.
    /// </summary>
    /// <remarks>
    /// The optional <c>CustomRules</c> array (<c>RuleId</c>, <c>Description</c>, <c>Weight</c>, <c>Pattern</c>) and
    /// <c>CustomPiiPatterns</c> array (<c>Category</c>, <c>Pattern</c>) are read relative to <paramref name="configuration"/>
    /// and registered as <see cref="AiGuardBuilder.AddRule"/> and <see cref="AiGuardBuilder.AddPiiPattern"/> would register them.
    /// Invalid entries throw immediately, so the error surfaces during application startup.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Configuration section (typically <c>AiGuard</c>).</param>
    /// <returns>A <see cref="AiGuardBuilder"/> for further configuration and chaining.</returns>
    /// <exception cref="InvalidOperationException">A <c>CustomRules</c> or <c>CustomPiiPatterns</c> entry is missing a
    /// value, has a weight outside [0, 1], a regex that does not compile, or a category that is not exactly one
    /// <see cref="PiiCategory"/> flag. The message names the array index of the entry.</exception>
    public static AiGuardBuilder AddAiGuard(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AiGuardOptions>().Bind(configuration).ValidateOnStart();
        services.AddSingleton<IValidateOptions<AiGuardOptions>, AiGuardOptionsValidator>();
        services.TryAddSingleton<IPromptInjectionDetector, RuleBasedPromptInjectionDetector>();
        services.TryAddSingleton<IPiiRedactor, RegexPiiRedactor>();

        var builder = new AiGuardBuilder(services);
        foreach (var rule in ReadCustomRules(configuration.GetSection("CustomRules")))
        {
            builder.AddRule(rule);
        }

        foreach (var pattern in ReadCustomPiiPatterns(configuration.GetSection("CustomPiiPatterns")))
        {
            builder.AddPiiPattern(pattern);
        }

        return builder;
    }

    private static List<InjectionRule> ReadCustomRules(IConfigurationSection section)
    {
        var rules = new List<InjectionRule>();
        foreach (var entry in section.GetChildren())
        {
            var where = $"CustomRules[{entry.Key}]";
            var weight = ParseWeight(RequireValue(entry, where, "Weight"), where);

            try
            {
                rules.Add(new InjectionRule(
                    RequireValue(entry, where, "RuleId"),
                    RequireValue(entry, where, "Description"),
                    weight,
                    RequireValue(entry, where, "Pattern")));
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException($"{where} is invalid: {ex.Message}", ex);
            }
        }

        return rules;
    }

    private static List<PiiPattern> ReadCustomPiiPatterns(IConfigurationSection section)
    {
        var patterns = new List<PiiPattern>();
        foreach (var entry in section.GetChildren())
        {
            var where = $"CustomPiiPatterns[{entry.Key}]";
            var categoryText = RequireValue(entry, where, "Category");
            if (!Enum.TryParse<PiiCategory>(categoryText, ignoreCase: true, out var category))
            {
                throw new InvalidOperationException($"{where} has an unknown Category '{categoryText}'.");
            }

            try
            {
                patterns.Add(new PiiPattern(category, RequireValue(entry, where, "Pattern")));
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException($"{where} is invalid: {ex.Message}", ex);
            }
        }

        return patterns;
    }

    private static string RequireValue(IConfigurationSection entry, string where, string key)
    {
        var value = entry[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"{where} is missing a value for '{key}'.");
        }

        return value;
    }

    private static double ParseWeight(string text, string where)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var weight))
        {
            throw new InvalidOperationException($"{where} has a Weight '{text}' that is not a number.");
        }

        return weight;
    }

    /// <summary>
    /// Adds <see cref="AiGuardMiddleware"/> to the request pipeline. Place it after authentication
    /// and before endpoint routing so blocked requests never reach handlers.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The same <paramref name="app"/> for chaining.</returns>
    public static IApplicationBuilder UseAiGuard(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseMiddleware<AiGuardMiddleware>();
    }
}
