using YATE.AvaloniaHost.Configuration;
using Xunit;

namespace YATE.Tests;

/// <summary>The window's <c>--config</c> option.</summary>
public sealed class SettingsFileOptionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("yate-settings-").FullName;

    private string Usual => Path.Combine(_folder, "YATE.config");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Without_the_option_the_usual_file_is_used()
    {
        Assert.Null(SettingsFileOption.GetFile([], Usual));
        Assert.Null(SettingsFileOption.GetFile(["game.cas"], Usual));
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData("--config", "station1.config")]
    [InlineData("--config", "station1")]
    [InlineData("--config=station1", null)]
    public void A_name_is_in_the_settings_folder_and_starts_as_a_copy(string first, string? second)
    {
        File.WriteAllText(Usual, "usual");
        string[] args = second is null ? [first] : [first, second];
        string file = SettingsFileOption.GetFile(args, Usual)!;
        Assert.Equal(Path.Combine(_folder, "station1.config"), file);
        Assert.Equal("usual", File.ReadAllText(file));

        File.WriteAllText(file, "own");
        Assert.Equal(file, SettingsFileOption.GetFile(args, Usual));
        Assert.Equal("own", File.ReadAllText(file));
    }

    [Fact]
    public void A_path_is_used_as_it_is()
    {
        string path = Path.Combine(_folder, "other", "my.settings");
        Assert.Equal(path, SettingsFileOption.GetFile(["--config", path], Usual));
        Assert.True(Directory.Exists(Path.GetDirectoryName(path)));
        Assert.False(File.Exists(path)); // there is nothing to copy
    }

    [Theory]
    [InlineData("--config")]
    [InlineData("--config=")]
    [InlineData("--config", "--other")]
    public void A_missing_name_is_an_error(params string[] args)
    {
        Assert.Throws<ArgumentException>(() => SettingsFileOption.GetFile(args, Usual));
    }
}
