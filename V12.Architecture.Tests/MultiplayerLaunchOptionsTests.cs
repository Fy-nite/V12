using System.Collections.Generic;
using V12.Core;
using V12.Core.Networking;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class MultiplayerLaunchOptionsTests
{
    [Fact]
    public void JoinWithoutPortUsesTheDefault()
    {
        var options = Parse("--join", "10.0.0.5");

        Assert.Equal("client", options.Mode);
        Assert.Equal("10.0.0.5", options.Host);
        Assert.Equal(MultiplayerLaunchOptions.DefaultPort, options.Port);
        Assert.True(options.IsClient);
    }

    [Fact]
    public void JoinAcceptsAnInlinePort()
    {
        var options = Parse("--join", "10.0.0.5:7788");

        Assert.Equal("client", options.Mode);
        Assert.Equal("10.0.0.5", options.Host);
        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void JoinAcceptsTheInlineEqualsForm()
    {
        var options = Parse("--join=10.0.0.5:7788");

        Assert.Equal("client", options.Mode);
        Assert.Equal("10.0.0.5", options.Host);
        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void JoinAddressPortWinsOverThePortSwitch()
    {
        var options = Parse("--join", "10.0.0.5:7788", "--port", "9000");

        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void BareHostHostsOnEveryInterface()
    {
        var options = Parse("--host", "--port", "7788");

        Assert.Equal("host", options.Mode);
        Assert.True(options.IsHost);
        Assert.Equal(MultiplayerLaunchOptions.AnyBindAddress, options.BindAddress);
        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void HostWithAnAddressBindsOnThatAddress()
    {
        var options = Parse("--host", "192.168.0.107");

        Assert.Equal("host", options.Mode);
        Assert.Equal("192.168.0.107", options.BindAddress);
        Assert.Equal(MultiplayerLaunchOptions.DefaultPort, options.Port);
    }

    [Fact]
    public void HostBindAcceptsAnInlinePort()
    {
        var options = Parse("--host", "192.168.0.107:7788");

        Assert.Equal("host", options.Mode);
        Assert.Equal("192.168.0.107", options.BindAddress);
        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void ExplicitBindHostsOnThatAddress()
    {
        var options = Parse("--bind", "192.168.0.107:7788");

        Assert.Equal("host", options.Mode);
        Assert.Equal("192.168.0.107", options.BindAddress);
        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void ModeHostPlusBindBindsOnThatAddress()
    {
        var options = Parse("--mode", "host", "--bind", "192.168.0.107");

        Assert.Equal("host", options.Mode);
        Assert.Equal("192.168.0.107", options.BindAddress);
    }

    [Fact]
    public void ModeClientPlusHostStillReadsAsJoin()
    {
        // The old "--host <address>" join shorthand only survives when the
        // caller also said client; bare "--host <address>" now binds.
        var options = Parse("--mode", "client", "--host", "10.0.0.5:7788");

        Assert.Equal("client", options.Mode);
        Assert.Equal("10.0.0.5", options.Host);
        Assert.Equal(7788, options.Port);
    }

    [Fact]
    public void ScriptStyleHostAddressIsAccepted()
    {
        // The run scripts call the join target HostAddress; using that spelling
        // from the app should not silently fall back to the environment.
        var options = Parse("--mode", "client", "-HostAddress", "192.168.0.107");

        Assert.Equal("client", options.Mode);
        Assert.Equal("192.168.0.107", options.Host);
    }

    [Fact]
    public void SoloAndOffWinOverFieldDefaults()
    {
        Assert.Equal("solo", Parse("--solo").Mode);
        Assert.Equal("solo", Parse("--off").Mode);
    }

    [Fact]
    public void DefaultModeAppliesWhenNothingIsPassed()
    {
        Assert.Equal("host", Parse().Mode);
        Assert.Equal("off", MultiplayerLaunchOptions.Parse(LaunchArguments.Empty, "off").Mode);
    }

    [Fact]
    public void EnvironmentFallbacksStillWork()
    {
        var environment = new Dictionary<string, string?>
        {
            ["V12_MP_MODE"] = "client",
            ["V12_MP_HOST"] = "10.0.0.9",
            ["V12_MP_PORT"] = "7001",
        };

        var options = MultiplayerLaunchOptions.Parse(LaunchArguments.Empty, environment: environment);

        Assert.Equal("client", options.Mode);
        Assert.Equal("10.0.0.9", options.Host);
        Assert.Equal(7001, options.Port);
    }

    [Fact]
    public void EnvironmentHostMayCarryAPort()
    {
        var environment = new Dictionary<string, string?>
        {
            ["V12_MP_MODE"] = "client",
            ["V12_MP_HOST"] = "10.0.0.9:7001",
        };

        var options = MultiplayerLaunchOptions.Parse(LaunchArguments.Empty, environment: environment);

        Assert.Equal("10.0.0.9", options.Host);
        Assert.Equal(7001, options.Port);
    }

    [Fact]
    public void HostModeIgnoresAStaleClientHostPort()
    {
        var environment = new Dictionary<string, string?>
        {
            ["V12_MP_HOST"] = "10.0.0.9:7001",
            ["V12_MP_PORT"] = "7777",
        };

        var options = MultiplayerLaunchOptions.Parse(
            LaunchArguments.Parse(new[] { "--host" }),
            environment: environment);

        Assert.Equal("host", options.Mode);
        Assert.Equal(MultiplayerLaunchOptions.AnyBindAddress, options.BindAddress);
        Assert.Equal(7777, options.Port);
    }

    [Fact]
    public void EnvironmentBindMayCarryAPort()
    {
        var environment = new Dictionary<string, string?>
        {
            ["V12_MP_MODE"] = "host",
            ["V12_MP_BIND"] = "192.168.0.107:7001",
            ["V12_MP_PORT"] = "7777",
        };

        var options = MultiplayerLaunchOptions.Parse(LaunchArguments.Empty, environment: environment);

        Assert.Equal("host", options.Mode);
        Assert.Equal("192.168.0.107", options.BindAddress);
        Assert.Equal(7001, options.Port);
    }

    [Theory]
    [InlineData("10.0.0.5", "10.0.0.5", null)]
    [InlineData("10.0.0.5:7788", "10.0.0.5", 7788)]
    [InlineData("example.local", "example.local", null)]
    [InlineData("[::1]:7788", "::1", 7788)]
    [InlineData("[::1]", "::1", null)]
    [InlineData("::1", "::1", null)]
    public void EndpointParsingHandlesDnsAndIpv6(string input, string expectedHost, int? expectedPort)
    {
        MultiplayerLaunchOptions.ParseEndpoint(input, out string host, out int? port);

        Assert.Equal(expectedHost, host);
        Assert.Equal(expectedPort, port);
    }

    private static MultiplayerLaunchOptions Parse(params string[] args)
        => MultiplayerLaunchOptions.Parse(
            LaunchArguments.Parse(args),
            environment: new Dictionary<string, string?>());
}
