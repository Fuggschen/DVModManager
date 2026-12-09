using DVModManager.Helpers;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class ModSearchTests
{
    private static bool Match(string query, params string?[] fields) =>
        ModSearchQuery.Parse(query).Matches(fields);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("OR |")]
    public void Parse_BlankQueryIsEmpty(string? query)
    {
        Assert.True(ModSearchQuery.Parse(query).IsEmpty);
    }

    [Fact]
    public void PlainWord_MatchesInsideAnyFieldIgnoringCase()
    {
        Assert.True(Match("SPAWN", "Car Spawner", "Someone"));
        Assert.True(Match("some", "Car Spawner", "Someone"));
        Assert.False(Match("tanker", "Car Spawner", "Someone"));
    }

    [Fact]
    public void Spaces_RequireEveryWord()
    {
        Assert.True(Match("car spawn", "Car Spawner"));
        Assert.False(Match("car tanker", "Car Spawner"));
    }

    [Fact]
    public void WordsMayMatchDifferentFields()
    {
        Assert.True(Match("spawner freight", "Car Spawner", "Author", "Freight"));
    }

    [Theory]
    [InlineData("coal OR oil")]
    [InlineData("coal | oil")]
    [InlineData("coal|oil")]
    public void Or_MatchesEitherWord(string query)
    {
        Assert.True(Match(query, "Coal Loader"));
        Assert.True(Match(query, "Oil Tanker"));
        Assert.False(Match(query, "Car Spawner"));
    }

    [Fact]
    public void Or_BindsTighterThanSpaces()
    {
        Assert.True(Match("coal OR oil tanker", "Oil Tanker"));
        Assert.False(Match("coal OR oil tanker", "Coal Loader"));
    }

    [Fact]
    public void LowercaseOr_IsAWord()
    {
        Assert.False(Match("coal or oil", "Oil Tanker"));
        Assert.True(Match("or", "Ore Wagon"));
    }

    [Fact]
    public void Minus_ExcludesMatches()
    {
        Assert.True(Match("car -tanker", "Car Spawner"));
        Assert.False(Match("car -tanker", "Car Tanker"));
        Assert.False(Match("-tanker", "Car", "Tanker Fans"));
    }

    [Fact]
    public void MinusInsideAWord_IsLiteral()
    {
        Assert.True(Match("multi-track", "Multi-Track Drifting"));
        Assert.True(Match("-", "Multi-Track"));
        Assert.False(Match("-", "Car Spawner"));
    }

    [Fact]
    public void Quotes_MatchWholeWordsOnly()
    {
        Assert.True(Match("\"car\"", "Car Spawner"));
        Assert.False(Match("\"car\"", "Carriage Lights"));
    }

    [Fact]
    public void QuotedPhrase_MatchesWordsInOrder()
    {
        Assert.True(Match("\"car spawner\"", "Better Car  Spawner"));
        Assert.False(Match("\"spawner car\"", "Car Spawner"));
        Assert.False(Match("\"car spawn\"", "Car Spawner"));
    }

    [Fact]
    public void NegatedQuote_ExcludesWholeWordsOnly()
    {
        Assert.True(Match("-\"car\"", "Carriage Lights"));
        Assert.False(Match("-\"car\"", "Car Spawner"));
    }

    [Fact]
    public void UnclosedQuote_RunsToTheEnd()
    {
        Assert.True(Match("\"car spawner", "Car Spawner"));
        Assert.False(Match("\"car spawner", "Car Spawners"));
    }

    [Fact]
    public void Wildcard_MatchesAnyText()
    {
        Assert.True(Match("loco*sim", "Locomotive Sim"));
        Assert.True(Match("\"loco*\"", "Locomotive Sim"));
        Assert.False(Match("\"loco*sim\"", "Locomotive Simulator"));
    }

    [Fact]
    public void RegexCharacters_AreLiteral()
    {
        Assert.True(Match("c++", "C++ Bridge"));
        Assert.True(Match("(beta)", "Mod (Beta)"));
        Assert.False(Match("a.c", "abc"));
    }

    [Fact]
    public void NullAndEmptyFields_NeverMatch()
    {
        Assert.False(Match("car", null, ""));
        Assert.True(Match("-car", null, ""));
    }
}
