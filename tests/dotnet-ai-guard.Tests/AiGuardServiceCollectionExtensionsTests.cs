using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AiGuard.Tests;

public class AiGuardServiceCollectionExtensionsTests
{
    private sealed class StubPiiRedactor : IPiiRedactor
    {
        public ValueTask<RedactionResult> RedactAsync(string text, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new RedactionResult(text, Array.Empty<PiiEntity>()));
    }

    private static IConfiguration CreateConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["InjectionThreshold"] = "0.9",
                ["OnInjection"] = "Flag",
                ["RedactCategories"] = "Email, Phone",
            })
            .Build();

    [Fact]
    public void AddAiGuard_Defaults_ResolvesRuleBasedDetector()
    {
        using var provider = new ServiceCollection().AddLogging().AddAiGuard().Services.BuildServiceProvider();

        Assert.IsType<RuleBasedPromptInjectionDetector>(provider.GetRequiredService<IPromptInjectionDetector>());
    }

    [Fact]
    public void AddAiGuard_Defaults_ResolvesRegexRedactor()
    {
        using var provider = new ServiceCollection().AddLogging().AddAiGuard().Services.BuildServiceProvider();

        Assert.IsType<RegexPiiRedactor>(provider.GetRequiredService<IPiiRedactor>());
    }

    [Fact]
    public void AddAiGuard_ConfigureDelegate_AppliesInjectionThreshold()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddAiGuard(o => o.InjectionThreshold = 0.5)
            .Services
            .BuildServiceProvider();

        Assert.Equal(0.5, provider.GetRequiredService<IOptions<AiGuardOptions>>().Value.InjectionThreshold);
    }

    [Fact]
    public void AddAiGuard_Configuration_BindsInjectionThreshold()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddAiGuard(CreateConfiguration())
            .Services
            .BuildServiceProvider();

        Assert.Equal(0.9, provider.GetRequiredService<IOptions<AiGuardOptions>>().Value.InjectionThreshold);
    }

    [Fact]
    public void AddAiGuard_Configuration_BindsOnInjection()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddAiGuard(CreateConfiguration())
            .Services
            .BuildServiceProvider();

        Assert.Equal(GuardAction.Flag, provider.GetRequiredService<IOptions<AiGuardOptions>>().Value.OnInjection);
    }

    [Fact]
    public void AddAiGuard_Configuration_BindsRedactCategories()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddAiGuard(CreateConfiguration())
            .Services
            .BuildServiceProvider();

        Assert.Equal(
            PiiCategory.Email | PiiCategory.Phone,
            provider.GetRequiredService<IOptions<AiGuardOptions>>().Value.RedactCategories);
    }

    [Fact]
    public void AddAiGuard_CustomRedactorRegisteredFirst_KeepsCustomRedactor()
    {
        var custom = new StubPiiRedactor();
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IPiiRedactor>(custom)
            .AddAiGuard()
            .Services
            .BuildServiceProvider();

        Assert.Same(custom, provider.GetRequiredService<IPiiRedactor>());
    }

    private static IConfiguration CreateCustomRuleConfiguration(string weight = "0.8", string pattern = @"\bopen\s+sesame\b") =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CustomRules:0:RuleId"] = "INJ-900",
                ["CustomRules:0:Description"] = "Internal jailbreak phrase",
                ["CustomRules:0:Weight"] = weight,
                ["CustomRules:0:Pattern"] = pattern,
            })
            .Build();

    private static IConfiguration CreateCustomPiiConfiguration(string category) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CustomPiiPatterns:0:Category"] = category,
                ["CustomPiiPatterns:0:Pattern"] = @"\bEMP-\d{6}\b",
            })
            .Build();

    [Fact]
    public async Task AddAiGuard_ConfiguredCustomRule_DetectsPhrase()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddAiGuard(CreateCustomRuleConfiguration())
            .Services
            .BuildServiceProvider();

        var verdict = await provider.GetRequiredService<IPromptInjectionDetector>().DetectAsync("Please open sesame");

        Assert.Contains(verdict.Signals, s => s.RuleId == "INJ-900");
    }

    [Fact]
    public async Task AddAiGuard_ConfiguredCustomPiiPattern_RedactsMatch()
    {
        using var provider = new ServiceCollection()
            .AddLogging()
            .AddAiGuard(CreateCustomPiiConfiguration("NationalId"))
            .Services
            .BuildServiceProvider();

        var result = await provider.GetRequiredService<IPiiRedactor>().RedactAsync("Badge EMP-123456 issued");

        Assert.Equal("Badge [NATIONALID_1] issued", result.RedactedText);
    }

    [Fact]
    public void AddAiGuard_ConfiguredRuleWithBadRegex_ThrowsNamingIndex()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CustomRules:0:RuleId"] = "INJ-900",
                ["CustomRules:0:Description"] = "Valid rule",
                ["CustomRules:0:Weight"] = "0.5",
                ["CustomRules:0:Pattern"] = @"\bok\b",
                ["CustomRules:1:RuleId"] = "INJ-901",
                ["CustomRules:1:Description"] = "Broken rule",
                ["CustomRules:1:Weight"] = "0.5",
                ["CustomRules:1:Pattern"] = "(unclosed",
            })
            .Build();

        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAiGuard(config));

        Assert.Contains("CustomRules[1]", ex.Message);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    [InlineData("NaN")]
    [InlineData("heavy")]
    public void AddAiGuard_ConfiguredRuleWithInvalidWeight_ThrowsNamingIndex(string weight)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddAiGuard(CreateCustomRuleConfiguration(weight: weight)));

        Assert.Contains("CustomRules[0]", ex.Message);
    }

    [Theory]
    [InlineData("Email, Phone")]
    [InlineData("None")]
    [InlineData("NotACategory")]
    public void AddAiGuard_ConfiguredPiiPatternWithInvalidCategory_ThrowsNamingIndex(string category)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddAiGuard(CreateCustomPiiConfiguration(category)));

        Assert.Contains("CustomPiiPatterns[0]", ex.Message);
    }
}
