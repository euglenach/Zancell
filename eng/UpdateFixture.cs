using Velopack.Sources;

namespace Zancell.Agent;

// Linked only into Zancell.Test. Feed the real GithubSource local release metadata,
// while still running the normal update manager, delta tool and application restart.
internal sealed class UpdateFixture(string root) : IFileDownloader
{
    public void PauseForInterruption()
    {
        string gate = Path.Combine(root, "hold-exit");
        if (!File.Exists(gate)) return;
        // Update.exe is waiting for the test Agent to leave. Let the harness
        // make the staged package unavailable during that interval.
        File.WriteAllText(Path.Combine(root, "handoff"), "");
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (File.Exists(gate) && timer.ElapsedMilliseconds < 5000) Thread.Sleep(25);
    }

    private string Feed(string url)
    {
        var uri = new Uri(url);
        string name = uri.Host == "api.github.com" ? "github.json" : uri.Segments[^1];
        if (name.Length == 0 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new InvalidDataException();
        lock (this)
        {
            File.AppendAllText(Path.Combine(root, "requests.log"), name + Environment.NewLine);
        }
        string path = Path.Combine(root, "feed", name);
        if (!File.Exists(path)) throw new HttpRequestException();
        return path;
    }

    public Task<string> DownloadString(string url, IDictionary<string, string>? headers, double timeout) =>
        File.ReadAllTextAsync(Feed(url));

    public Task<byte[]> DownloadBytes(string url, IDictionary<string, string>? headers, double timeout) =>
        File.ReadAllBytesAsync(Feed(url));

    public async Task DownloadFile(string url, string targetFile, Action<int> progress,
        IDictionary<string, string>? headers, double timeout, CancellationToken cancelToken)
    {
        string path = Feed(url);
        await using var input = File.OpenRead(path);
        await using var output = File.Create(targetFile);
        progress(5);
        if (File.Exists(Path.Combine(root, "disconnect")))
        {
            byte[] first = new byte[4096];
            int count = await input.ReadAsync(first, cancelToken);
            await output.WriteAsync(first.AsMemory(0, count), cancelToken);
            throw new HttpRequestException();
        }
        await input.CopyToAsync(output, cancelToken);
        progress(100);
    }
}
