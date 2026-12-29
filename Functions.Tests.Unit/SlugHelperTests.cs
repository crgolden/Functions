namespace Functions.Tests.Unit;

using Functions.Churches;

[Trait("Category", "Unit")]
public sealed class SlugHelperTests
{
    [Fact]
    public void ToSlug_TwoWords_JoinsThemWithOneDashAndLowersThem()
    {
        // Arrange
        var firstWord = Generated.NewLettersOnlyToken();
        var secondWord = Generated.NewLettersOnlyToken();

        // Act
        var slug = SlugHelper.ToSlug($"{firstWord.ToUpperInvariant()} {secondWord.ToUpperInvariant()}");

        // Assert
        Assert.Equal($"{firstWord}-{secondWord}", slug);
    }

    [Fact]
    public void ToSlug_ABlankValue_ProducesNothing()
    {
        // Arrange
        var blank = Generated.NewBlankRun();

        // Act
        var slug = SlugHelper.ToSlug(blank);

        // Assert
        Assert.Empty(slug);
    }

    [Fact]
    public void ToSlug_LeadingSeparators_AreDropped()
    {
        // Arrange
        var word = Generated.NewLettersOnlyToken();

        // Act
        var slug = SlugHelper.ToSlug($"{Generated.NewBlankRun()}{word}");

        // Assert
        Assert.Equal(word, slug);
    }

    [Fact]
    public void ToSlug_ARunOfPunctuationBetweenWords_CollapsesToOneDash()
    {
        // Arrange
        var firstWord = Generated.NewLettersOnlyToken();
        var secondWord = Generated.NewLettersOnlyToken();
        var punctuationRun = Generated.NewPunctuationRun();

        // Act
        var slug = SlugHelper.ToSlug($"{firstWord}{punctuationRun}{secondWord}");

        // Assert
        Assert.Equal($"{firstWord}-{secondWord}", slug);
    }

    [Fact]
    public void ToSlug_TrailingSeparators_AreDropped()
    {
        // Arrange
        var firstWord = Generated.NewLettersOnlyToken();
        var secondWord = Generated.NewLettersOnlyToken();

        // Act
        var slug = SlugHelper.ToSlug($"{firstWord} {secondWord}!");

        // Assert
        Assert.Equal($"{firstWord}-{secondWord}", slug);
    }
}
