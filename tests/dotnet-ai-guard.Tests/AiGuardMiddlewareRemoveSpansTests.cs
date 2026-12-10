namespace AiGuard.Tests;

public sealed class AiGuardMiddlewareRemoveSpansTests
{
    private const string Text = "abcdefghij";

    private static InjectionSignal Signal(int start, int length) =>
        new("INJ-000", "test rule", 0.5, new TextSpan(start, length));

    private static InjectionSignal NoSpan() =>
        new("INJ-000", "test rule", 0.5, null);

    [Fact]
    public void RemoveSpans_NoSignals_ReturnsTextUnchanged()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, []);

        Assert.Equal(Text, result);
    }

    [Fact]
    public void RemoveSpans_OverlappingSpans_RemovesUnionOfBoth()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(0, 5), Signal(3, 5)]);

        Assert.Equal("ij", result);
    }

    [Fact]
    public void RemoveSpans_OverlappingSpansGivenInReverseOrder_RemovesUnionOfBoth()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(3, 5), Signal(0, 5)]);

        Assert.Equal("ij", result);
    }

    [Fact]
    public void RemoveSpans_NestedSpan_RemovesOuterSpanOnly()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(2, 4), Signal(3, 1)]);

        Assert.Equal("abghij", result);
    }

    [Fact]
    public void RemoveSpans_IdenticalDuplicateSpans_RemovesSpanOnce()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(2, 3), Signal(2, 3)]);

        Assert.Equal("abfghij", result);
    }

    [Fact]
    public void RemoveSpans_AdjacentSpans_RemovesBothWithoutGap()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(0, 2), Signal(2, 3)]);

        Assert.Equal("fghij", result);
    }

    [Fact]
    public void RemoveSpans_SpanEndingAtEndOfText_RemovesTail()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(7, 3)]);

        Assert.Equal("abcdefg", result);
    }

    [Fact]
    public void RemoveSpans_SignalWithNullSpan_IsIgnored()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [NoSpan(), Signal(1, 2), NoSpan()]);

        Assert.Equal("adefghij", result);
    }

    [Fact]
    public void RemoveSpans_SpanPastEndOfText_IsClampedToText()
    {
        var result = AiGuardMiddleware.RemoveSpans(Text, [Signal(8, 10)]);

        Assert.Equal("abcdefgh", result);
    }
}
