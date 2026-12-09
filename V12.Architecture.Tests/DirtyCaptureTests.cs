using System;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.NetworkCable;
using V12.Core.Networking;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// State applied from the network must never be captured as local dirt. If it is,
/// a host re-broadcasts the pose a client just sent, the owner receives its own
/// stale pose back, and the remote body updates on every other tick.
/// </summary>
public sealed class DirtyCaptureTests
{
    [Fact]
    public void ElementPoseAppliedFromTheNetwork_IsNotQueuedAgain()
    {
        var cables = new NetworkCables();
        var tracker = new DirtyTracker(cables, "test://capture")
        {
            IsAuthority = true,
            HasConnectedPeer = () => true,
            MaxBatchSize = 0,
        };
        var element = new Element("Avatar") { Uid = Guid.NewGuid() };
        tracker.TrackElement(element);

        tracker.WithCaptureSuppressed(() =>
            element.LocalTransform = new TRS(new Vector3(1f, 0f, 0f)));

        Assert.Equal(0, tracker.PendingElementCount);

        // A full send pass leaves the wire quiet: the pose came from a peer, so
        // echoing it back is exactly the feedback loop this guards against.
        tracker.SendDirtyUpdates();
        Assert.False(cables.SendQueue.TryDequeue(out _));

        // A local write still queues and sends, so the suppression is not over-broad.
        element.LocalTransform = new TRS(new Vector3(2f, 0f, 0f));
        Assert.Equal(1, tracker.PendingElementCount);
    }

    [Fact]
    public void ComponentDirtyFromANetworkApply_IsNotQueuedAgain()
    {
        var tracker = NewTracker();
        var element = new Element("Avatar");
        var probe = new DirtyProbe();
        element.AddComponent(probe);
        tracker.TrackElement(element);

        tracker.WithCaptureSuppressed(probe.NotifyDirty);
        Assert.Equal(0, tracker.PendingComponentCount);

        probe.NotifyDirty();
        Assert.Equal(1, tracker.PendingComponentCount);
    }

    [Fact]
    public void Authority_DoesNotSendAPoseForAnElementAnotherPeerSimulates()
    {
        BsonConfig.Initialize();
        var cables = new NetworkCables();
        var tracker = new DirtyTracker(cables, "test://capture")
        {
            IsAuthority = true,
            HasConnectedPeer = () => true,
            MaxBatchSize = 0,
            // The host does not simulate this element; its owner does.
            CanSendElement = _ => false,
        };

        var element = new Element("RemoteAvatar") { Uid = Guid.NewGuid() };
        tracker.TrackElement(element);
        element.LocalTransform = new TRS(new Vector3(3f, 0f, 0f));

        tracker.SendDirtyUpdates();

        Assert.False(cables.SendQueue.TryDequeue(out _));

        // The same queued pose is sent once the peer simulates the element.
        tracker.CanSendElement = _ => true;
        element.LocalTransform = new TRS(new Vector3(4f, 0f, 0f));
        tracker.SendDirtyUpdates();

        Assert.True(cables.SendQueue.TryDequeue(out var message));
        Assert.Equal(MessageType.WorldElementUpdate, message.MessageType);
    }

    private static DirtyTracker NewTracker() => new(new NetworkCables(), "test://capture")
    {
        IsAuthority = true,
        HasConnectedPeer = () => true,
        MaxBatchSize = 0,
    };

    private sealed class DirtyProbe : ComponentBase
    {
        public override string Name => "Dirty Probe";
    }
}
