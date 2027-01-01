using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace F10Recorder;

internal static class TrialCopyChecks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

    internal static void Run(string root)
    {
        static void Check(bool ok)
        {
            if (!ok)
            {
                throw new IOException("Unexpected trial copy disposition.");
            }
        }
        static void Idle() { }
        static void Reject(Action action)
        {
            try { action(); } catch (IOException) { return; }
            throw new IOException("Missing rejection.");
        }

        string source = Path.Combine(root, "fixture");
        byte[] bytes = [1, 2, 3, 4];
        File.WriteAllBytes(source, bytes);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        Reject(() => TrialCopies.OpenFixture(source, new string('0', 64)).Dispose());
        try
        {
            // Both the limit and the digest are wrong. The size check has to
            // reject the opened file before the hashing pass reads any data.
            TrialCopies.OpenFixture(source, new string('0', 64), bytes.Length - 1).Dispose();
            throw new InvalidOperationException("Accepted a fixture larger than the remaining budget.");
        }
        catch (IOException error) when (error.Message == "Fixture exceeds byte limit.")
        {
            using var exact = TrialCopies.OpenFixture(source, digest, bytes.Length);
            Check(exact.ReadByte() == 1);
        }
        using (var first = TrialCopies.OpenFixture(source, digest))
        {
            using (var second = TrialCopies.OpenFixture(source, digest))
                Check(second.ReadByte() == 1);
            Reject(() => File.WriteAllBytes(source, bytes));
            Check(first.ReadByte() == 1);
        }

        foreach (string scenario in new[] { "pass", "failure", "shared", "changed", "reader", "interrupted",
            "source-changed", "missing", "replacement", "truncated", "extra-stream" })
        {
            string run = Directory.CreateDirectory(Path.Combine(root, scenario)).FullName;
            string file = Path.Combine(run, "lane");
            string unknown = Path.Combine(run, "unknown");
            File.WriteAllBytes(unknown, bytes);
            var copies = new TrialCopies(run);
            Reject(() => copies.Create(source, file + ":lane", 0, 2, Idle));
            Reject(() => copies.Create(source, file, 3, 2, Idle));
            Reject(() => copies.Create(source, Path.Combine(root, "foreign"), 0, 2, Idle));
            copies.Create(source, file, 1, 2, Idle);
            Check(File.ReadAllBytes(file).SequenceEqual(new byte[] { 2, 3 }));
            Reject(() => copies.Create(source, file, 1, 2, Idle));
            if (scenario == "shared")
            {
                Check(CreateHardLinkW(file + ".alias", file, IntPtr.Zero));
            }
            if (scenario == "extra-stream")
            {
                File.WriteAllBytes(file + ":unexpected", bytes);
            }
            if (scenario == "changed")
            {
                File.WriteAllBytes(file, [5, 6]);
            }
            if (scenario == "replacement")
            {
                File.Move(file, file + ".old");
                File.WriteAllBytes(file, [2, 3]);
            }
            if (scenario == "truncated")
            {
                File.WriteAllBytes(source, [1]);
            }
            if (scenario == "source-changed")
            {
                File.WriteAllBytes(source, [0, 0, 0, 0]);
            }
            if (scenario == "missing")
            {
                File.Move(source, source + ".held");
            }
            using var reader = scenario == "reader" ? File.OpenRead(file) : null;
            if (scenario == "interrupted")
            {
                Reject(() => copies.Finish(true, () => throw new IOException("Controlled interruption")));
            }
            else
            {
                copies.Finish(scenario != "failure", Idle);
            }
            copies.Finish(true, Idle);
            Check(File.Exists(file) == (scenario != "pass") && File.Exists(unknown));
            Check(File.Exists(Path.Combine(run, "trial-copies.json")));
            Check(File.Exists(Path.Combine(run, "trial-copies-closed.json")) ==
                (scenario != "failure" && scenario != "interrupted"));
            if (scenario == "missing")
            {
                File.Move(source + ".held", source);
            }
            if (scenario is "source-changed" or "truncated")
            {
                File.WriteAllBytes(source, bytes);
            }
        }
        // Lose the controller between dispositions. Re-entering Finish cannot
        // remove any more inputs, including a replacement at a retired name.
        string mixed = Directory.CreateDirectory(Path.Combine(root, "partial")).FullName;
        string a = Path.Combine(mixed, "a"), b = Path.Combine(mixed, "b");
        var interrupted = new TrialCopies(mixed);
        interrupted.Create(source, a, 0, 2, Idle);
        interrupted.Create(source, b, 2, 2, Idle);
        Reject(() => interrupted.Finish(true, () =>
        {
            if (File.Exists(Path.Combine(mixed, "copy-00.json")))
            {
                throw new IOException("Interrupted after retirement");
            }
        }));
        Check(!File.Exists(a) && File.Exists(b));
        File.WriteAllText(a, "replacement");
        interrupted.Finish(true, Idle);
        Check(File.ReadAllText(a) == "replacement" && File.Exists(b) && !File.Exists(Path.Combine(mixed, "trial-copies-closed.json")));
        Console.WriteLine("Passed shared fixture, ownership, retention and interruption controls.");
    }
}
