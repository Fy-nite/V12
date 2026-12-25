using System;
using System.Collections.Generic;
using V12.Components;
using V12.Core.Rendering;
using V12.Rendering;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class RenderViewFilterTests
{
    private static readonly Guid WorldA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid WorldB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static RenderViewSnapshot View(
        long id,
        Guid world,
        uint layer = RenderLayers.Default,
        bool active = true)
        => new()
        {
            ViewId = id,
            WorldId = world,
            LayerMask = layer,
            IsActive = active,
        };

    private static RenderableSnapshot Item(Guid world, params long[] excluded)
        => new()
        {
            ElementId = 1,
            WorldId = world,
            LayerMask = RenderLayers.Default,
            ExcludedViewIds = excluded.Length == 0 ? null : excluded,
        };

    [Fact]
    public void NoExclusionsKeepsNormalRouting()
    {
        var allowed = new List<long>();

        bool filtered = RenderViewFilter.TryResolveAllowedViews(
            Item(WorldA), new[] { View(10, WorldA) }, allowed);

        Assert.False(filtered);
        Assert.Empty(allowed);
    }

    [Fact]
    public void ExcludedViewIsDropped()
    {
        var allowed = new List<long>();

        bool filtered = RenderViewFilter.TryResolveAllowedViews(
            Item(WorldA, 10),
            new[] { View(10, WorldA), View(20, WorldA) },
            allowed);

        Assert.True(filtered);
        Assert.Equal(new long[] { 20 }, allowed);
    }

    [Fact]
    public void ExcludedFromEveryViewEmitsNothing()
    {
        var allowed = new List<long>();

        bool filtered = RenderViewFilter.TryResolveAllowedViews(
            Item(WorldA, 10, 20),
            new[] { View(10, WorldA), View(20, WorldA) },
            allowed);

        Assert.True(filtered);
        Assert.Empty(allowed);
    }

    [Fact]
    public void ExplicitViewIdStillWinsAndCanBeExcluded()
    {
        var allowed = new List<long>();
        var views = new[] { View(10, WorldA), View(20, WorldA) };

        var renderable = Item(WorldA, 10);
        renderable.ViewId = 20;
        Assert.True(RenderViewFilter.TryResolveAllowedViews(renderable, views, allowed));
        Assert.Equal(new long[] { 20 }, allowed);

        renderable = Item(WorldA, 20);
        renderable.ViewId = 20;
        Assert.True(RenderViewFilter.TryResolveAllowedViews(renderable, views, allowed));
        Assert.Empty(allowed);
    }

    [Fact]
    public void ViewsOfOtherWorldsAreNotAllowed()
    {
        var allowed = new List<long>();

        RenderViewFilter.TryResolveAllowedViews(
            Item(WorldA, 30),
            new[] { View(10, WorldB), View(20, WorldA) },
            allowed);

        Assert.Equal(new long[] { 20 }, allowed);
    }

    [Fact]
    public void LayerMismatchAndInactiveViewsAreNotAllowed()
    {
        var allowed = new List<long>();

        RenderViewFilter.TryResolveAllowedViews(
            Item(WorldA, 99),
            new[]
            {
                View(10, WorldA, RenderLayers.Ui),
                View(20, WorldA, active: false),
                View(30, WorldA),
            },
            allowed);

        Assert.Equal(new long[] { 30 }, allowed);
    }

    [Fact]
    public void NoViewsFallsBackToNormalRouting()
    {
        var allowed = new List<long>();

        bool filtered = RenderViewFilter.TryResolveAllowedViews(
            Item(WorldA, 10), Array.Empty<RenderViewSnapshot>(), allowed);

        Assert.False(filtered);
    }

    [Fact]
    public void RenderFilterRemapsAndMatchesExcludedViews()
    {
        var filter = new RenderFilterComponent { ViewId = 10 };
        filter.ExcludedViewIds.Add(20);

        filter.RemapElementIds(new Dictionary<long, long> { [10] = 100, [20] = 200 });

        Assert.Equal(100, filter.ViewId);
        Assert.Equal(new long[] { 200 }, filter.ExcludedViewIds);
        Assert.True(filter.ExcludesView(200));
        Assert.False(filter.ExcludesView(20));
        Assert.False(filter.ExcludesView(0));
    }
}
