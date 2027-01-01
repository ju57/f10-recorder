#nullable enable

using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace F10Recorder;

internal static class EngineDownloadChecks
{
    internal static int Run(string root)
    {
        if (Directory.Exists(root))
        {
            throw new IOException("Use a fresh download check directory.");
        }
        TrustedStorage.CreatePrivateDirectory(root);
        RecorderHost.Initialize(root);
        MediaDependency.RootDirectory = Path.Combine(root, "managed");
        HttpClient.DefaultProxy = new WebProxy();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var uri = new Uri($"http://{listener.LocalEndpoint}/archive");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var server = Serve(listener, deadline.Token);
        string file = Path.Combine(root, "success.zip");
        MediaDependency.Download(uri, file);
        if (File.ReadAllText(file) != "fixture")
        {
            throw new IOException("Redirected payload changed.");
        }

        string bin = Path.GetDirectoryName(MediaDependency.ExecutablePath)!;
        TrustedStorage.CreatePrivateDirectory(MediaDependency.RootDirectory);
        TrustedStorage.CreatePrivateDirectory(Path.GetDirectoryName(bin)!);
        TrustedStorage.CreatePrivateDirectory(bin);
        File.WriteAllText(MediaDependency.ExecutablePath, "existing");
        foreach (string expected in new[] { "interrupted", "503", "checksum" })
        {
            int result = MediaDependency.Install(root, true, (source, archive) =>
            {
                if (source.AbsoluteUri != MediaDependency.PackageUrl)
                {
                    throw new InvalidOperationException("Unexpected source.");
                }
                try
                {
                    MediaDependency.Download(uri, archive);
                }
                catch (HttpIOException ex) when (ex.HttpRequestError == HttpRequestError.ResponseEnded)
                {
                    throw new IOException("interrupted", ex);
                }
            });
            string error = File.ReadAllText(Path.Combine(root, "media-install-error.txt"));
            if (result != 1 || !error.Contains(expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"Expected {expected}, received {error}");
            }
            if (Directory.EnumerateDirectories(MediaDependency.RootDirectory, ".install-*").Any()
                || File.ReadAllText(MediaDependency.ExecutablePath) != "existing")
            {
                throw new IOException("Staging leaked or existing engine changed.");
            }
        }
        server.GetAwaiter().GetResult();
        Console.WriteLine("Passed redirect, payload, interruption, HTTP error, checksum, reporting and cleanup checks.");
        return 0;
    }

    private static async Task Serve(TcpListener listener, CancellationToken token)
    {
        string[] replies =
        [
            "302 Found\r\nLocation: /target\r\nContent-Length: 0",
            "200 OK\r\nContent-Length: 7",
            "200 OK\r\nContent-Length: 40",
            "503 Unavailable\r\nContent-Length: 7",
            "200 OK\r\nContent-Length: 7"
        ];
        foreach (string reply in replies)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream);
            bool agent = false;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            {
                agent |= line == "User-Agent: F10Recorder-Setup/1.0";
            }
            if (!agent)
            {
                throw new IOException("Missing setup user agent.");
            }
            string body = reply.StartsWith("302", StringComparison.Ordinal) ? "" : "fixture";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {reply}\r\nConnection: close\r\n\r\n{body}"), token);
        }
    }
}
