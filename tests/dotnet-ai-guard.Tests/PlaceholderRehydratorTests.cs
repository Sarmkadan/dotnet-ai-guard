namespace AiGuard.Tests;

public class PlaceholderRehydratorTests
{
    private const string Original = "Email me at a@b.com and call 555-123-4567";

    private static RegexPiiRedactor CreateRedactor()
    {
        var monitor = new TestOptionsMonitor<AiGuardOptions>(new AiGuardOptions { RedactCategories = PiiCategory.All });
        return new RegexPiiRedactor(monitor);
    }

    [Fact]
    public async Task Rehydrate_RedactedOriginal_RestoresOriginalText()
    {
        var result = await CreateRedactor().RedactAsync(Original);

        var rehydrated = PlaceholderRehydrator.Rehydrate(result.RedactedText, Original, result);

        Assert.Equal(Original, rehydrated);
    }

    [Fact]
    public async Task Rehydrate_LlmStyleOutput_ContainsOriginalEmail()
    {
        var result = await CreateRedactor().RedactAsync(Original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("Sure, I will write to [EMAIL_1] tomorrow", Original, result);

        Assert.Contains("a@b.com", rehydrated);
    }

    [Fact]
    public async Task Rehydrate_UnknownToken_LeavesTokenUnchanged()
    {
        var result = await CreateRedactor().RedactAsync(Original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("Value: [FOO_9]", Original, result);

        Assert.Equal("Value: [FOO_9]", rehydrated);
    }

    [Fact]
    public async Task Rehydrate_OutputWithoutPlaceholders_ReturnsInputUnchanged()
    {
        var result = await CreateRedactor().RedactAsync(Original);
        const string output = "Nothing to restore here.";

        var rehydrated = PlaceholderRehydrator.Rehydrate(output, Original, result);

        Assert.Equal(output, rehydrated);
    }

    [Fact]
    public async Task Rehydrate_RepeatedPlaceholder_ReplacesEveryOccurrence()
    {
        var result = await CreateRedactor().RedactAsync(Original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("[EMAIL_1] and again [EMAIL_1]", Original, result);

        Assert.Equal("a@b.com and again a@b.com", rehydrated);
    }

    private const string RoundTripOriginal =
        "Mail john.doe@example.com, call +49 178 5729777, pay with 4111 1111 1111 1111, IBAN DE89370400440532013000.";

    private static RegexPiiRedactor CreateRedactor(PiiCategory categories)
    {
        var monitor = new TestOptionsMonitor<AiGuardOptions>(new AiGuardOptions { RedactCategories = categories });
        return new RegexPiiRedactor(monitor);
    }

    [Fact]
    public async Task Rehydrate_RoundTripWithEmailPhoneCardAndIban_RestoresOriginalText()
    {
        var result = await CreateRedactor(PiiCategory.All).RedactAsync(RoundTripOriginal);

        Assert.Equal(4, result.Entities.Count);
        var rehydrated = PlaceholderRehydrator.Rehydrate(result.RedactedText, RoundTripOriginal, result);

        Assert.Equal(RoundTripOriginal, rehydrated);
    }

    [Fact]
    public async Task Rehydrate_ReorderedAndRepeatedPlaceholders_RestoresEachOccurrence()
    {
        const string original = "Mail john.doe@example.com or call +49 178 5729777";
        var result = await CreateRedactor(PiiCategory.All).RedactAsync(original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("[PHONE_1] ... [EMAIL_1] ... [EMAIL_1]", original, result);

        Assert.Equal("+49 178 5729777 ... john.doe@example.com ... john.doe@example.com", rehydrated);
    }

    [Theory]
    [InlineData("[EMAIL_9]")]
    [InlineData("[email_1]")]
    [InlineData("[EMAIL_]")]
    public async Task Rehydrate_UnknownOrLookalikePlaceholder_LeavesTokenUnchanged(string token)
    {
        var result = await CreateRedactor().RedactAsync(Original);

        var rehydrated = PlaceholderRehydrator.Rehydrate(token, Original, result);

        Assert.Equal(token, rehydrated);
    }

    [Fact]
    public async Task Rehydrate_MultiWordCreditCardPlaceholder_RestoresCardNumber()
    {
        const string original = "Card 4111 1111 1111 1111 on file";
        var result = await CreateRedactor(PiiCategory.CreditCard).RedactAsync(original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("Charged [CREDITCARD_1]", original, result);

        Assert.Equal("Charged 4111 1111 1111 1111", rehydrated);
    }

    [Fact]
    public async Task Rehydrate_MultiWordIpAddressPlaceholder_RestoresAddress()
    {
        const string original = "Host 192.168.1.10 is up";
        var result = await CreateRedactor(PiiCategory.IpAddress).RedactAsync(original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("Reached [IPADDRESS_1]", original, result);

        Assert.Equal("Reached 192.168.1.10", rehydrated);
    }

    [Fact]
    public async Task Rehydrate_MultiWordNationalIdPlaceholder_RestoresIdentifier()
    {
        const string original = "Tax ID 65929970489 on file";
        var result = await CreateRedactor(PiiCategory.NationalId).RedactAsync(original);

        var rehydrated = PlaceholderRehydrator.Rehydrate("Filed as [NATIONALID_1]", original, result);

        Assert.Equal("Filed as 65929970489", rehydrated);
    }
}
