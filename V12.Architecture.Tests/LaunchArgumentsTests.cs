using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class LaunchArgumentsTests
{
    [Fact]
    public void ParsesValueForms()
    {
        var args = LaunchArguments.Parse(new[] { "--mode", "host", "--port=7777", "-x", "1" });

        Assert.Equal("host", args.Get("mode"));
        Assert.Equal(7777, args.GetInt("port"));
        Assert.Equal("1", args.Get("x"));
    }

    [Fact]
    public void BareFlagReadsAsTrue()
    {
        var args = LaunchArguments.Parse(new[] { "--host", "--port", "7777" });

        Assert.True(args.GetBool("host"));
        Assert.True(args.Has("host"));

        // The flag must not swallow the next option as its value.
        Assert.Equal(7777, args.GetInt("port"));
    }

    [Fact]
    public void LastValueWins()
    {
        var args = LaunchArguments.Parse(new[] { "--port", "7777", "--port=9000" });
        Assert.Equal(9000, args.GetInt("port"));
    }

    [Fact]
    public void NamesAreCaseInsensitiveAndDashesAreStripped()
    {
        var args = LaunchArguments.Parse(new[] { "--Mode", "client" });

        Assert.Equal("client", args.Get("mode"));
        Assert.Equal("client", args.Get("MODE"));
        Assert.Equal("client", args.Get("--mode"));
    }

    [Fact]
    public void BoolSpellingsAreAccepted()
    {
        var args = LaunchArguments.Parse(new[]
        {
            "--a", "true", "--b", "0", "--c", "off", "--d", "yes", "--e",
        });

        Assert.True(args.GetBool("a"));
        Assert.False(args.GetBool("b", fallback: true));
        Assert.False(args.GetBool("c", fallback: true));
        Assert.True(args.GetBool("d"));
        Assert.True(args.GetBool("e"));
        Assert.True(args.GetBool("missing", fallback: true));
    }

    [Fact]
    public void NegativeNumberIsAValueNotAnOption()
    {
        var args = LaunchArguments.Parse(new[] { "--pitch", "-1.5" });

        Assert.Equal(-1.5f, args.GetFloat("pitch"), 3);
    }

    [Fact]
    public void DoubleDashEndsOptions()
    {
        var args = LaunchArguments.Parse(new[] { "--host", "--", "--not-an-option", "tail" });

        Assert.True(args.GetBool("host"));
        Assert.False(args.Has("not-an-option"));
        Assert.Equal(new[] { "--not-an-option", "tail" }, args.Positional);
    }

    [Fact]
    public void PositionalArgumentsAreKept()
    {
        var args = LaunchArguments.Parse(new[] { "map", "--port", "7777", "team-red" });

        Assert.Equal(new[] { "map", "team-red" }, args.Positional);
        Assert.Equal(7777, args.GetInt("port"));
    }

    [Fact]
    public void MissingOptionUsesTheFallback()
    {
        var args = LaunchArguments.Parse(new[] { "--other", "1" });

        Assert.Null(args.Get("mode"));
        Assert.Equal("host", args.Get("mode", "host"));
        Assert.Equal(7777, args.GetInt("port", 7777));
        Assert.False(args.GetBool("host"));
        Assert.False(args.Has("mode"));
    }

    [Fact]
    public void EmptyParseIsSafe()
    {
        Assert.Same(LaunchArguments.Empty, LaunchArguments.Parse(null));
        Assert.Empty(LaunchArguments.Empty.Options);
        Assert.Empty(LaunchArguments.Empty.Positional);
        Assert.Equal(string.Empty, LaunchArguments.Empty.ToString());
    }

    [Fact]
    public void ToStringQuotesWhatNeedsQuoting()
    {
        var args = LaunchArguments.Parse(new[] { "--world", "my world", "--name=a" });

        string line = args.ToString();
        Assert.Contains("--world \"my world\"", line);
        Assert.Contains("--name=a", line);
    }

    [Fact]
    public void GameRootExposesTheParsedArguments()
    {
        var root = new GameRoot();

        root.LaunchArguments = LaunchArguments.Parse(new[] { "--mode", "client" });

        Assert.Equal("client", root.LaunchArguments.Get("mode"));
    }
}
