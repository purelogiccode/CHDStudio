namespace CHDStudio.Tests;

public class SingleInstanceTests : IDisposable
{
    private readonly string _dir;

    public SingleInstanceTests()
    {
        _dir = Path.Join(
            Path.GetTempPath(),
            "chdstudio_single_instance_" + Guid.NewGuid().ToString("N")
        );
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }
        catch (Exception ex)
            when (ex is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException
            )
        {
            // ignored
        }
    }

    [Fact]
    public void AcquireFileLock_SecondAcquisitionFailsUntilReleased()
    {
        var lockPath = Path.Join(_dir, "nested", "instance.lock");

        Assert.True(App.TryAcquireSingleInstanceFileLock(lockPath, out var first));
        Assert.NotNull(first);

        Assert.False(App.TryAcquireSingleInstanceFileLock(lockPath, out var second));
        Assert.Null(second);

        first.Dispose();

        Assert.True(App.TryAcquireSingleInstanceFileLock(lockPath, out var third));
        Assert.NotNull(third);
        third.Dispose();
    }
}
