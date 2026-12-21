using System.Text;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>A throwaway folder for one test class, so nothing touches the real %LOCALAPPDATA%\ClearPath.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"clearpath-tests-{Guid.NewGuid():N}");

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Left for the operating system's temp cleanup.
        }
    }
}

public sealed class DeviceTokenStoreTests : IDisposable
{
    private const string Server = "https://clearpath.example.com";
    private readonly TempFolder folder = new();

    public void Dispose() => folder.Dispose();

    [Fact]
    public void A_stored_token_is_read_back()
    {
        var path = folder.File("device.dat");
        new DeviceTokenStore(path).Write(Server, "token-123");

        Assert.Equal("token-123", new DeviceTokenStore(path).Read(Server));
    }

    [Fact]
    public void The_folder_is_created_when_it_does_not_exist()
    {
        var path = folder.File(@"nested\deeper\device.dat");

        new DeviceTokenStore(path).Write(Server, "token-123");

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void The_token_is_not_stored_as_readable_text()
    {
        var path = folder.File("device.dat");
        new DeviceTokenStore(path).Write(Server, "token-123-very-recognisable");

        var raw = Encoding.UTF8.GetString(File.ReadAllBytes(path)) + Encoding.Unicode.GetString(File.ReadAllBytes(path));

        Assert.DoesNotContain("token-123-very-recognisable", raw);
        Assert.DoesNotContain("clearpath.example.com", raw);
    }

    [Fact]
    public void A_token_from_one_server_is_never_sent_to_another()
    {
        var store = new DeviceTokenStore(folder.File("device.dat"));
        store.Write(Server, "token-123");

        Assert.Null(store.Read("https://other.example.com"));
        Assert.Null(store.Read("https://clearpath.example.com.attacker.example"));
        Assert.Null(store.Read(""));
    }

    [Theory]
    [InlineData("https://clearpath.example.com/")]
    [InlineData("  https://clearpath.example.com  ")]
    [InlineData("HTTPS://CLEARPATH.EXAMPLE.COM")]
    public void The_same_server_written_differently_still_matches(string serverUrl)
    {
        var store = new DeviceTokenStore(folder.File("device.dat"));
        store.Write(Server, "token-123");

        Assert.Equal("token-123", store.Read(serverUrl));
    }

    [Fact]
    public void A_missing_file_means_not_enrolled()
    {
        Assert.Null(new DeviceTokenStore(folder.File("device.dat")).Read(Server));
    }

    [Theory]
    [InlineData("")]
    [InlineData("this is not an encrypted token file")]
    public void A_damaged_file_means_not_enrolled(string contents)
    {
        Directory.CreateDirectory(folder.Path);
        var path = folder.File("device.dat");
        File.WriteAllText(path, contents);

        Assert.Null(new DeviceTokenStore(path).Read(Server));
    }

    [Fact]
    public void Clear_forgets_the_token_and_can_be_called_twice()
    {
        var store = new DeviceTokenStore(folder.File("device.dat"));
        store.Write(Server, "token-123");

        store.Clear();
        store.Clear();

        Assert.Null(store.Read(Server));
        Assert.False(File.Exists(folder.File("device.dat")));
    }

    [Fact]
    public void Writing_again_replaces_the_token()
    {
        var store = new DeviceTokenStore(folder.File("device.dat"));
        store.Write(Server, "old");
        store.Write(Server, "new");

        Assert.Equal("new", store.Read(Server));
    }
}
