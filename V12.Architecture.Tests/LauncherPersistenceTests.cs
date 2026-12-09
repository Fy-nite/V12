using System;
using System.IO;
using V12.Basic.Launcher;
using Xunit;

namespace V12.Architecture.Tests;

/// <summary>
/// Launcher state persistence is a JSON round-trip through a temporary file.
/// Loads validate before applying, so a missing or malformed file leaves the
/// live component untouched.
/// </summary>
public sealed class LauncherPersistenceTests
{
    [Fact]
    public void SaveAndLoadRoundTripsAllFields()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "v12-launcher-tests",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "launcher.json");

        try
        {
            var state = new LauncherStateComponent
            {
                SaveId = "slot-1",
                InsertedMediaId = "pc-media",
                EquippedToolId = "world-editor",
                CurrentWorld = "MainPoint",
            };
            state.Slots.Add(new MediaSlotState
            {
                SlotElementName = "Shelf",
                MediaId = "shelf-media",
            });
            state.Slots.Add(new MediaSlotState
            {
                SlotElementName = "Drive",
                MediaId = "pc-media",
            });
            state.UnlockedMedia.Add("alpha");
            state.UnlockedMedia.Add("beta");

            Assert.True(state.SaveToFile(path));
            Assert.True(File.Exists(path));

            var loaded = new LauncherStateComponent();
            Assert.True(loaded.LoadFromFile(path));

            Assert.Equal("slot-1", loaded.SaveId);
            Assert.Equal("pc-media", loaded.InsertedMediaId);
            Assert.Equal("world-editor", loaded.EquippedToolId);
            Assert.Equal("MainPoint", loaded.CurrentWorld);
            Assert.Equal(2, loaded.Slots.Count);
            Assert.Equal("Shelf", loaded.Slots[0].SlotElementName);
            Assert.Equal("shelf-media", loaded.Slots[0].MediaId);
            Assert.Equal(2, loaded.UnlockedMedia.Count);
            Assert.Equal("alpha", loaded.UnlockedMedia[0]);
            Assert.Equal("beta", loaded.UnlockedMedia[1]);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LoadMissingFileReturnsFalseAndLeavesStateUntouched()
    {
        var state = new LauncherStateComponent
        {
            SaveId = "keep",
            CurrentWorld = "KeepWorld",
        };
        state.Slots.Add(new MediaSlotState
        {
            SlotElementName = "Shelf",
            MediaId = "keep-media",
        });

        string path = Path.Combine(
            Path.GetTempPath(),
            Guid.NewGuid().ToString("N") + ".json");

        Assert.False(state.LoadFromFile(path));
        Assert.Equal("keep", state.SaveId);
        Assert.Equal("KeepWorld", state.CurrentWorld);
        Assert.Single(state.Slots);
    }

    [Fact]
    public void LoadInvalidJsonReturnsFalseAndLeavesStateUntouched()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "v12-launcher-tests",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "launcher.json");

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, "{ this is not valid json");

            var state = new LauncherStateComponent
            {
                SaveId = "keep",
                CurrentWorld = "KeepWorld",
            };

            Assert.False(state.LoadFromFile(path));
            Assert.Equal("keep", state.SaveId);
            Assert.Equal("KeepWorld", state.CurrentWorld);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
