using System.Buffers.Binary;
using YATE.Automation.Capture;
using YATE.Core.Emulation;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

public sealed class SavedGameTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "yate-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SavedGameStore _store;

    public SavedGameTests()
    {
        _store = new SavedGameStore(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void A_game_continues_from_its_save()
    {
        using var session = new EmulatorSession { FastBootEnabled = true };
        session.ColdReset();
        session.CompleteFastBoot();
        byte[] state = session.SaveState();
        ulong clock = session.Core.TotalTStates;
        SavedGame save = _store.Save("Game", "Before the boss", state, Screenshot.Take(session.Core).ToPngAsDisplayed());
        session.RunFrames(20);

        session.LoadState(File.ReadAllBytes(save.File));

        Assert.Equal(clock, session.Core.TotalTStates);
        Assert.Equal("Before the boss", save.Name);
        Assert.Equal(save, Assert.Single(_store.GetSaves("Game")));
        byte[] picture = File.ReadAllBytes(save.PictureFile!);
        Assert.Equal(PortableTvcVideo.Width, BinaryPrimitives.ReadInt32BigEndian(picture.AsSpan(16)));
        Assert.Equal(2 * PortableTvcVideo.Height, BinaryPrimitives.ReadInt32BigEndian(picture.AsSpan(20)));
    }

    [Fact]
    public void Each_game_has_its_own_saves_and_the_newest_is_first()
    {
        Assert.Empty(_store.GetGames());
        Assert.Empty(_store.GetSaves("Alpha"));
        Assert.Equal("Save 1", _store.GetNextName("Alpha"));

        SavedGame old = _store.Save("Alpha", "Save 9", [1], []);
        _store.Save("Alpha", "v1.5", [2], []);
        _store.Save("Beta", "Save 1", [3], []);
        File.SetLastWriteTime(old.File, DateTime.Now.AddDays(-1));

        Assert.Equal(["Alpha", "Beta"], _store.GetGames());
        Assert.Equal(["v1.5", "Save 9"], _store.GetSaves("Alpha").Select(save => save.Name));
        Assert.Equal("Save 10", _store.GetNextName("Alpha"));
        Assert.Equal("Alpha", _store.FindGame(old.File));
        Assert.Null(_store.FindGame(Path.Combine(_folder, "loose" + MachineStateFile.Extension)));
        Assert.Null(_store.FindGame(Path.Combine(_folder, "Alpha", "deeper", "x" + MachineStateFile.Extension)));
    }

    [Fact]
    public void A_save_can_be_replaced()
    {
        Assert.False(_store.Contains("Game", "Save 1"));
        _store.Save("Game", "Save 1", [1], []);
        Assert.True(_store.Contains("Game", "Save 1"));

        SavedGame save = _store.Save("Game", "Save 1", [2, 3], []);

        Assert.Equal([2, 3], File.ReadAllBytes(save.File));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(save.File)!).Length); // the state and the picture
    }

    [Theory]
    [InlineData("Level 2: boss?", "Level 2_ boss_")]
    [InlineData("..", "_")]
    [InlineData("  ", "_")]
    [InlineData(@"..\..\x", ".._.._x")]
    [InlineData("../x", ".._x")]
    [InlineData("con", "_con")]
    [InlineData("COM1.old", "_COM1.old")]
    [InlineData("Név. ", "Név")]
    public void Any_name_becomes_a_file_in_the_folder(string name, string fileName)
    {
        Assert.Equal(fileName, SavedGameStore.ToFileName(name));

        SavedGame save = _store.Save(name, name, [1], []);

        Assert.Equal(Path.Combine(_store.Folder, fileName, fileName + MachineStateFile.Extension), save.File);
        Assert.True(File.Exists(save.File));
    }

    [Fact]
    public void The_volume_changes_what_is_played_without_a_jump()
    {
        const int frames = 100;
        var queue = new AudioSampleQueue(1000, 2);
        short[] sound = Enumerable.Repeat((short)10_000, 2 * frames).ToArray();
        var played = new short[2 * frames];

        Assert.Equal(sound, Play());
        queue.Volume = 0.5f;
        short[] fading = Play();
        Assert.InRange(fading[0], 9_900, 10_000);
        Assert.Equal(5_000, fading[^1]);
        Assert.All(Enumerable.Range(2, fading.Length - 2), i => Assert.InRange(fading[i - 2] - fading[i], 0, 100));
        Assert.All(Play(), sample => Assert.Equal(5_000, sample));
        queue.Volume = 0;
        Play();
        Assert.All(Play(), sample => Assert.Equal(0, sample));
        queue.Volume = 1;
        Play();
        Assert.Equal(sound, Play());

        short[] Play()
        {
            queue.Enqueue(sound);
            queue.Dequeue(played, frames);

            return [.. played];
        }
    }
}
