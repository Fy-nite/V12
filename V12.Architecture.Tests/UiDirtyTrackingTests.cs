using System.Numerics;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Interfaces.Renderer;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Guards the split between 3D render invalidation and UI invalidation. A live
/// scene moves every frame; that must not force a full UI recapture. A UI
/// property change must force one.
/// </summary>
public sealed class UiDirtyTrackingTests
{
    private static GameRoot NewRoot()
    {
        var root = new GameRoot();
        root.ConsumeRenderDirty();
        root.ConsumeUiDirty();
        return root;
    }

    [Fact]
    public void RenderOnlyDirty_DoesNotInvalidateUi()
    {
        var root = NewRoot();

        root.MarkRenderOnlyDirty();

        Assert.True(root.ConsumeRenderDirty());
        Assert.False(root.ConsumeUiDirty());
    }

    [Fact]
    public void UiDirty_AlsoRequestsARenderFrame()
    {
        var root = NewRoot();

        root.MarkUiDirty();

        Assert.True(root.ConsumeRenderDirty());
        Assert.True(root.ConsumeUiDirty());
    }

    [Fact]
    public void TransformChange_DoesNotInvalidateUi()
    {
        var root = NewRoot();
        var element = new Element("Mover");
        root.ConsumeRenderDirty();
        root.ConsumeUiDirty();

        element.LocalTransform = new TRS
        {
            Position = new Vector3(1f, 2f, 3f),
            Rotation = Quaternion.Identity,
            Scale = Vector3.One,
        };

        Assert.True(root.ConsumeRenderDirty());
        Assert.False(root.ConsumeUiDirty());
    }

    [Fact]
    public void UiComponentPropertyChange_InvalidatesUi()
    {
        var root = NewRoot();
        var label = new LabelComponent("before");
        root.ConsumeRenderDirty();
        root.ConsumeUiDirty();

        label.Text = "after";

        Assert.True(root.ConsumeRenderDirty());
        Assert.True(root.ConsumeUiDirty());
    }

    [Fact]
    public void SceneComponentPropertyChange_DoesNotInvalidateUi()
    {
        var root = NewRoot();
        var mesh = new MeshComponent { Width = 1f };
        root.ConsumeRenderDirty();
        root.ConsumeUiDirty();

        mesh.Width = 2f;

        Assert.True(root.ConsumeRenderDirty());
        Assert.False(root.ConsumeUiDirty());
    }

    [Fact]
    public void AddingAChild_InvalidatesUi()
    {
        var root = NewRoot();
        var parent = new Element("Parent");
        root.ConsumeRenderDirty();
        root.ConsumeUiDirty();

        parent.AddChild(new Element("Child"));

        Assert.True(root.ConsumeUiDirty());
    }
}
