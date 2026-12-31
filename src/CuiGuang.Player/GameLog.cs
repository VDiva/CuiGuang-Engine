using System.Threading.Channels;

namespace CuiGuang.Player;

// Neither a slow disk nor a burst of script messages should stall the rendering or audio thread.
internal sealed class GameLog : IDisposable
{
    readonly Channel<string> entries = Channel.CreateBounded<string>(new BoundedChannelOptions(2048)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest
    });
    readonly Task writer;

    public GameLog(bool server)
    {
        Debug.Sink = message => entries.Writer.TryWrite(message);
        writer = Task.Run(() => Write(server ? "Server" : "Player"));
    }

    async Task Write(string name)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"CuiGuang{name}-{Environment.ProcessId}.log");
            using var file = new StreamWriter(path, false);
            while (await entries.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                for (int i = 0; i < 256 && entries.Reader.TryRead(out var line); ++i) file.WriteLine(line);
                await file.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            entries.Writer.TryComplete();
        }
    }

    public void Dispose()
    {
        Debug.Sink = null;
        entries.Writer.TryComplete();
        writer.Wait(TimeSpan.FromSeconds(1));
    }
}
