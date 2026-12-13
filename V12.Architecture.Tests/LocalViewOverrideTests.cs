using System;
using V12.Components;
using V12.Core;
using Xunit;

namespace V12.Architecture.Tests;

public sealed class LocalViewOverrideTests
{
    [Fact]
    public void OwnerOnly_HidesForTheOwningPeerAndRestoresForOthers()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Override");
        var avatar = new Element("Avatar") { Uid = Guid.NewGuid() };
        var head = new Element("Head");
        avatar.AddChild(head);

        var view = new LocalViewOverrideComponent { Targets = "Head" };
        avatar.AddComponent(view);
        world.AddElement(avatar);

        var session = root.FindWorldSession(world)!;
        session.Authority = WorldAuthority.Remote;
        session.LocalPlayerId = 7;
        session.Authorities.Assign(world, avatar, 7);

        // The owning peer loses the head; the body stays.
        view.Update(1f / 60f);
        Assert.True(avatar.Active);
        Assert.False(head.Active);

        // Another peer with the same replicated component keeps the head.
        session.LocalPlayerId = 8;
        view.Update(1f / 60f);
        Assert.True(head.Active);
    }

    [Fact]
    public void OwnerOnly_OnAPartElement_ResolvesTheOwningAvatar()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Override");
        var avatar = new Element("Avatar") { Uid = Guid.NewGuid() };
        var head = new Element("head");
        avatar.AddChild(head);

        // Attached to the part itself, not the avatar root.
        var view = new LocalViewOverrideComponent { Targets = "self" };
        head.AddComponent(view);
        world.AddElement(avatar);

        var session = root.FindWorldSession(world)!;
        session.Authority = WorldAuthority.Remote;
        session.LocalPlayerId = 7;
        session.Authorities.Assign(world, avatar, 7);

        view.Update(1f / 60f);
        Assert.False(head.Active);

        session.LocalPlayerId = 8;
        view.Update(1f / 60f);
        Assert.True(head.Active);
    }

    [Fact]
    public void XrTargets_HideOnlyWhileXrTrackingIsRegistered()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Override");
        var avatar = new Element("Avatar");
        var head = new Element("Head");
        var leftHand = new Element("LeftHand");
        avatar.AddChild(head);
        avatar.AddChild(leftHand);

        var view = new LocalViewOverrideComponent
        {
            Targets = "Head",
            XrTargets = "LeftHand",
            OnlyForLocalOwner = false,
        };
        avatar.AddComponent(view);
        world.AddElement(avatar);

        view.Update(1f / 60f);
        Assert.False(head.Active);
        Assert.True(leftHand.Active);

        root.Registry.Register("XRTrackingService", new object());
        view.Update(1f / 60f);
        Assert.False(leftHand.Active);

        root.Registry.Unregister("XRTrackingService");
        view.Update(1f / 60f);
        Assert.True(leftHand.Active);
    }

    [Fact]
    public void TargetPaths_ResolveFromOwnerAndWorldRoot()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Override");

        var worldRoot = new Element("WorldRoot");
        var avatar = new Element("Avatar_7") { Uid = Guid.NewGuid() };
        var rig = new Element("XRRig");
        var ownHead = new Element("Head");
        rig.AddChild(ownHead);
        avatar.AddChild(rig);

        var other = new Element("Avatar_8");
        var otherHead = new Element("Head");
        other.AddChild(otherHead);

        worldRoot.AddChild(avatar);
        worldRoot.AddChild(other);
        world.AddElement(worldRoot);

        var view = new LocalViewOverrideComponent
        {
            Targets = "/Avatar_7/XRRig/Head; ../Avatar_8/Head",
            OnlyForLocalOwner = false,
        };
        avatar.AddComponent(view);

        view.Update(1f / 60f);
        Assert.False(ownHead.Active);
        Assert.False(otherHead.Active);

        view.Enabled = false;
        view.Update(1f / 60f);
        Assert.True(ownHead.Active);
        Assert.True(otherHead.Active);
    }

    [Fact]
    public void ExistingInactiveState_IsRestoredNotOverwritten()
    {
        var root = new GameRoot();
        var world = root.CreateWorld("Override");
        var avatar = new Element("Avatar");
        var head = new Element("Head") { Active = false };
        avatar.AddChild(head);

        var view = new LocalViewOverrideComponent
        {
            Targets = "Head",
            OnlyForLocalOwner = false,
        };
        avatar.AddComponent(view);
        world.AddElement(avatar);

        view.Update(1f / 60f);
        Assert.False(head.Active);

        // The component hid an element that game logic had already hidden. It
        // must restore that state, not force it visible.
        view.Enabled = false;
        view.Update(1f / 60f);
        Assert.False(head.Active);
    }
}
