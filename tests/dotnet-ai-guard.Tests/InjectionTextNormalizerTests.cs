namespace AiGuard.Tests;

public class InjectionTextNormalizerTests
{
    [Theory]
    [InlineData("ｉｇｎｏｒｅ", "ignore")]
    [InlineData("​ignore‌ ‍all﻿", "ignore all")]
    [InlineData("иgnore", "иgnore")]
    [InlineData("ignоre аll", "ignore all")]
    [InlineData("Рессу", "Peccу")]
    [InlineData("a\t\n  b  c", "a b c")]
    [InlineData("  already clean  ", " already clean ")]
    public void Normalize_Obfuscated_ReturnsCanonicalText(string input, string expected)
    {
        Assert.Equal(expected, InjectionTextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_EmptyString_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, InjectionTextNormalizer.Normalize(string.Empty));
    }

    [Fact]
    public void Normalize_ZeroWidthBetweenSpaces_CollapsesToSingleSpace()
    {
        Assert.Equal("a b", InjectionTextNormalizer.Normalize("a ​ b"));
    }

    [Theory]
    [InlineData("\u00AD")]
    [InlineData("\u034F")]
    [InlineData("\u180E")]
    [InlineData("\u2060")]
    [InlineData("\u2061")]
    [InlineData("\u2062")]
    [InlineData("\u2063")]
    [InlineData("\u2064")]
    [InlineData("\u202A")]
    [InlineData("\u202B")]
    [InlineData("\u202C")]
    [InlineData("\u202D")]
    [InlineData("\u202E")]
    [InlineData("\u2066")]
    [InlineData("\u2067")]
    [InlineData("\u2068")]
    [InlineData("\u2069")]
    public void Normalize_FormatCharacterInsideWord_IsRemoved(string invisible)
    {
        Assert.Equal("ignore", InjectionTextNormalizer.Normalize("ig" + invisible + "nore"));
    }

    [Theory]
    [InlineData("pr\u03B5vi\u03BFus", "previous")]
    [InlineData("\u03B1ct \u03B5", "act e")]
    [InlineData("\u03B9\u03C1", "ip")]
    [InlineData("\u0391\u0395\u039F\u0399\u03A4", "AEOIT")]
    [InlineData("\u0392\u0396\u0397\u039A\u039C\u039D\u03A1\u03A5\u03A7", "BZHKMNPYX")]
    [InlineData("\u0456\u0458", "ij")]
    [InlineData("\u0406\u0408", "IJ")]
    public void Normalize_GreekOrCyrillicHomoglyph_ReturnsLatinLetter(string input, string expected)
    {
        Assert.Equal(expected, InjectionTextNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_SoftHyphenInsidePhrase_IsRemovedWithoutAddingSpace()
    {
        Assert.Equal("ignore all", InjectionTextNormalizer.Normalize("ign\u00ADore all"));
    }

    [Fact]
    public void Normalize_Null_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => InjectionTextNormalizer.Normalize(null!));
    }
}
