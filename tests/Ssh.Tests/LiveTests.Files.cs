using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Renci.SshNet;
using Renci.SshNet.Common;
using Ssh.App;
using Session = Ssh.App.Session;

namespace Ssh.Tests;

/// <summary>The file browser's live tests (PLAN.md 7.1): SFTP on an open connection.</summary>
public sealed partial class LiveTests
{
    [TestMethod]
    public async Task An_sftp_client_borrows_the_connection()
    {
        RequireFixture();
        using var key = new PrivateKeyFile(KeyPath("client_ed25519"));
        using var ssh = new SshClient(TestHost, ModernPort, PasswordUser, key);
        ssh.Connect();
        SftpClient files = ssh.OpenSftpClient();
        Assert.AreEqual("/home/sshtest", await files.ResolvePathAsync(".", CancellationToken.None));
        files.Dispose();
        Assert.IsTrue(ssh.IsConnected, "disposing the sftp client leaves the connection open");
        using SftpClient again = ssh.OpenSftpClient();
        Assert.AreEqual("/home/sshtest", await again.ResolvePathAsync(".", CancellationToken.None));
    }

    [TestMethod]
    public async Task A_link_is_removed_not_its_target()
    {
        RequireFixture();
        string folder = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{folder}' && printf keep > '{folder}/keep.txt' && ln -s keep.txt '{folder}/link' && ln -s keep.txt '{folder}/other'");
        try
        {
            using var key = new PrivateKeyFile(KeyPath("client_ed25519"));
            using var ssh = new SshClient(TestHost, ModernPort, PasswordUser, key);
            ssh.Connect();
            using SftpClient files = ssh.OpenSftpClient();
            files.LiteralPaths = true;

            await files.DeleteFileAsync($"{folder}/link", CancellationToken.None);

            Assert.AreEqual("keep", RemoteRun($"cat '{folder}/keep.txt'").Trim(), "keep.txt is still there");
            Assert.AreEqual("gone", RemoteRun($"test -L '{folder}/link' && echo here || echo gone").Trim(), "the link is gone");
            Assert.AreEqual(
                $"{folder}/keep.txt",
                await files.ResolvePathAsync($"{folder}/other", CancellationToken.None),
                "resolving a path still asks the server");
        }
        finally
        {
            RemoteRun($"rm -rf '{folder}'");
        }
    }

    [TestMethod]
    public async Task The_server_side_lists_a_folder()
    {
        RequireFixture();
        string folder = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{folder}/sub' && printf hello > '{folder}/five.txt' && printf x > '{folder}/.hidden' && ln -s five.txt '{folder}/link' && mkfifo '{folder}/pipe'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles? files = session.OpenFiles(out string? refusal);
                Assert.IsNotNull(files, refusal);
                await using (files)
                {
                    IReadOnlyList<FileEntry> entries = await files.ListAsync(folder);
                    Assert.AreEqual(5, entries.Count, string.Join(", ", entries.Select(entry => $"{entry.Name}:{entry.Kind}")));
                    Assert.AreEqual(FileKind.Folder, entries.Single(entry => entry.Name == "sub").Kind);
                    FileEntry five = entries.Single(entry => entry.Name == "five.txt");
                    Assert.AreEqual(FileKind.File, five.Kind);
                    Assert.AreEqual(5, five.Size);
                    Assert.AreEqual(RemoteRun($"stat -c %U '{folder}/five.txt'").Trim(), five.Owner, "the owner's name");
                    Assert.AreEqual(RemoteRun($"stat -c %G '{folder}/five.txt'").Trim(), five.Group, "the group's name");
                    Assert.AreEqual(RemoteRun($"stat -c %A '{folder}/five.txt'").Trim()[1..], five.Permissions, "the permissions");
                    foreach (string name in new[] { "sub", "link" })
                    {
                        FileEntry entry = entries.Single(candidate => candidate.Name == name);
                        Assert.AreEqual(RemoteRun($"stat -c %U '{folder}/{name}'").Trim(), entry.Owner, $"{name}'s owner");
                        Assert.AreEqual(RemoteRun($"stat -c %G '{folder}/{name}'").Trim(), entry.Group, $"{name}'s group");
                    }
                    FileEntry hidden = entries.Single(entry => entry.Name == ".hidden");
                    Assert.AreEqual(FileKind.File, hidden.Kind);
                    Assert.IsTrue(hidden.Hidden, "a leading dot is hidden");
                    Assert.AreEqual(FileKind.Link, entries.Single(entry => entry.Name == "link").Kind);
                    Assert.AreEqual(FileKind.Other, entries.Single(entry => entry.Name == "pipe").Kind);
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{folder}'");
        }
    }

    [TestMethod]
    public async Task Files_outlive_the_terminal()
    {
        RequireFixture();
        string folder = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{folder}' && printf hi > '{folder}/a.txt'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "the files did not open");
            Assert.AreEqual(2, session.SharedCount, "the file tab counts on the connection");
            await session.DisposeAsync();
            IReadOnlyList<FileEntry> entries = await files.ListAsync(folder);
            Assert.AreEqual("a.txt", entries.Single().Name, "the files outlive the terminal");
            await files.DisposeAsync();
            Assert.IsFalse(files.IsConnected, "the files are closed");
        }
        finally
        {
            RemoteRun($"rm -rf '{folder}'");
        }
    }

    [TestMethod]
    public async Task A_server_without_sftp_says_so()
    {
        RequireFixture();
        (Session session, ShellCapture output) = await OpenShellAsync(KeyboardPort, KeyAuth("client_ed25519"));
        await using (session)
        {
            Assert.IsNull(session.OpenFiles(out string? refusal));
            Assert.AreEqual("the server does not offer file transfer (SFTP)", refusal);
            await WriteAsync(session, "echo still-$((2+2))\r");
            Assert.IsTrue(await output.WaitForAsync("still-4", TimeSpan.FromSeconds(10)), output.Text);
        }

        // A server whose SFTP start writes text and then stops (vetting E-7):
        // the open must give up and say so instead of waiting for ever. The text
        // is no length an answer has, so it gives up at once, after the channel's
        // 5 s close wait at most: 10 s is past that and short of the 15 s the
        // app's own timeout would take (the 2026-12-14 slow-test findings, D).
        (Session stuck, _) = await OpenShellAsync(
            ModernPort,
            PasswordAuth(),
            options: new ConnectOptions { Timeout = TimeSpan.FromSeconds(3) },
            user: "sshtestnosftp");
        await using (stuck)
        {
            Task<(RemoteFiles? Files, string? Refusal)> open = Task.Run(() =>
            {
                RemoteFiles? files = stuck.OpenFiles(out string? refusal);
                return (files, refusal);
            });
            (RemoteFiles? opened, string? filesRefusal) = (null, null);
            try
            {
                (opened, filesRefusal) = await open.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
                Assert.Fail("the files waited for an SFTP server that never answers");
            }

            Assert.IsNull(opened);
            Assert.AreEqual("the server's file transfer (SFTP) sent something else · does a login script print text?", filesRefusal);
            Assert.AreEqual(1, stuck.SharedCount, "the file tab's channel count was released");
        }
    }

    [TestMethod]
    public async Task A_full_connection_refuses_files()
    {
        RequireFixture();
        (Session first, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
        var shells = new List<Session>();
        try
        {
            for (int i = 0; i < 9; i++)
            {
                Session? extra = first.OpenSharedShell(120, 40, out string? refusal);
                Assert.IsNotNull(extra, refusal);
                shells.Add(extra);
            }

            Task<(RemoteFiles? Files, string? Refusal)> open = Task.Run(() =>
            {
                RemoteFiles? files = first.OpenFiles(out string? refusal);
                return (files, refusal);
            });
            (RemoteFiles? opened, string? filesRefusal) = await open.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.IsNull(opened);
            Assert.AreEqual("the server allows no more channels on this connection", filesRefusal);
        }
        finally
        {
            foreach (Session shell in shells)
            {
                await shell.DisposeAsync();
            }

            await first.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task A_folder_copies_both_ways()
    {
        RequireFixture();
        string source = Path.Combine(_directory, "source");
        string backup = Path.Combine(_directory, "backup");
        Directory.CreateDirectory(Path.Combine(source, "sub"));
        Directory.CreateDirectory(backup);
        File.WriteAllBytes(Path.Combine(source, "empty.bin"), []);
        byte[] big = new byte[3 * 1024 * 1024];
        Random.Shared.NextBytes(big);
        File.WriteAllBytes(Path.Combine(source, "big.bin"), big);
        File.WriteAllText(Path.Combine(source, "sub", "note.txt"), "note");

        // A folder of small files: they copy several at once (CopyQueue.Lanes), each whole.
        Directory.CreateDirectory(Path.Combine(source, "many"));
        long manyBytes = 0;
        for (int i = 0; i < 60; i++)
        {
            string text = string.Concat(Enumerable.Repeat($"small {i} ", (i * 100) + 1));
            File.WriteAllText(Path.Combine(source, "many", $"m{i:00}.txt"), text);
            manyBytes += text.Length;
        }

        // A tree big enough for the listing to overlap the copy: 200 more small
        // files in four folders, so the folder's total arrives mid-copy.
        long treeBytes = manyBytes + (3 * 1024 * 1024) + 4;
        for (int folder = 0; folder < 4; folder++)
        {
            string sub = Path.Combine(source, "many", $"n{folder}");
            Directory.CreateDirectory(sub);
            for (int i = 0; i < 50; i++)
            {
                File.WriteAllText(Path.Combine(sub, $"x{i:00}.txt"), new string('x', 1024));
                treeBytes += 1024;
            }
        }

        // Marked after the folder and too big to go beside others, so the last report has every byte of the small ones.
        File.WriteAllBytes(Path.Combine(_directory, "last.bin"), big[..(2 * 1024 * 1024)]);
        treeBytes += 2 * 1024 * 1024;

        var changed = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.SetLastWriteTimeUtc(file, changed);
        }

        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var toServer = new CopyQueue(new LocalFiles(), files);
                    var upReports = new List<CopyProgress>();
                    toServer.Progressed += p =>
                    {
                        lock (upReports)
                        {
                            upReports.Add(p);
                        }
                    };
                    CopyReport there = await RunCopyAsync(
                        toServer,
                        [
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("source", FileKind.Folder, 0, changed, false), remote),
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("last.bin", FileKind.File, 2 * 1024 * 1024, changed, false), remote),
                        ],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual(264, there.Copied, there.Summary);
                    Assert.AreEqual(0, there.Failed.Count, there.Summary);
                    Assert.IsGreaterThan(1, toServer.MostAtOnce, "small files went up several at once");
                    lock (upReports)
                    {
                        Assert.IsTrue(upReports.All(p => p.FileNumber >= 1), "a folder batch counts its files");
                        int counted = upReports.FindIndex(p => p.FileCount is not null && p.BatchTotal is not null);
                        Assert.IsTrue(counted >= 0, "the folder's total arrives");
                        for (int i = counted; i < upReports.Count; i++)
                        {
                            Assert.AreEqual(264, upReports[i].FileCount, "the folder's file count, from then on");
                            Assert.AreEqual(treeBytes, upReports[i].BatchTotal, "the folder's total, from then on");
                        }

                        Assert.IsTrue(
                            upReports.All(p => p.BatchTotal is not { } total || p.BatchDone <= total),
                            "never more copied than the total");
                        Assert.AreEqual(treeBytes, upReports.Max(p => p.BatchDone), "the batch's bytes, the nested files' included");
                    }

                    Assert.AreEqual(string.Empty, RemoteRun($"find '{remote}/source' -name '*.shh-part'"), "no part on the server");

                    var toHere = new CopyQueue(new LocalFiles(), files);
                    var downReports = new List<CopyProgress>();
                    toHere.Progressed += p =>
                    {
                        lock (downReports)
                        {
                            downReports.Add(p);
                        }
                    };

                    // One is already there, in a folder whose files go beside those of the folders around it.
                    string own = Path.Combine(backup, "source", "many", "n1", "x07.txt");
                    Directory.CreateDirectory(Path.GetDirectoryName(own)!);
                    File.WriteAllText(own, "somebody's own");
                    var asked = new List<string>();
                    toHere.AskExisting = (existing, _) =>
                    {
                        asked.Add(Path.Combine(existing.Folder, existing.Name));
                        return Task.FromResult(ExistingAnswer.Skip);
                    };
                    CopyReport here = await RunCopyAsync(
                        toHere,
                        [
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("source", FileKind.Folder, 0, changed, false), backup, Ask: true),
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("last.bin", FileKind.File, 2 * 1024 * 1024, changed, false), backup, Ask: true),
                        ],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual(own, string.Join('|', asked), "one question, about that file in its folder");
                    Assert.AreEqual("somebody's own", File.ReadAllText(own), "it is left as it was");
                    string whole = new('x', 1024);
                    Assert.AreEqual(199, Directory.GetFiles(Path.Combine(backup, "source", "many"), "x*.txt", SearchOption.AllDirectories).Count(path => File.ReadAllText(path) == whole), "the others of the four folders are whole");
                    Assert.AreEqual(263, here.Copied, here.Summary);
                    Assert.AreEqual(0, here.Failed.Count, here.Summary);
                    Assert.IsGreaterThan(1, toHere.MostAtOnce, "small files came back several at once");
                    lock (downReports)
                    {
                        Assert.IsTrue(downReports.All(p => p.FileNumber >= 1), "a folder batch counts its files coming back");
                        int counted = downReports.FindIndex(p => p.FileCount is not null && p.BatchTotal is not null);
                        Assert.IsTrue(counted >= 0, "the folder's total arrives");
                        for (int i = counted; i < downReports.Count; i++)
                        {
                            Assert.AreEqual(264, downReports[i].FileCount, "the folder's file count coming back, from then on");
                            Assert.AreEqual(treeBytes, downReports[i].BatchTotal, "the folder's total coming back, from then on");
                        }

                        Assert.IsTrue(
                            downReports.All(p => p.BatchTotal is not { } total || p.BatchDone <= total),
                            "never more copied than the total");
                        Assert.AreEqual(treeBytes, downReports.Max(p => p.BatchDone), "the batch's bytes coming back, the nested files' included");
                    }

                    Assert.AreEqual(Sha(Path.Combine(source, "big.bin")), Sha(Path.Combine(backup, "source", "big.bin")), "the bytes");
                    Assert.AreEqual(0, new FileInfo(Path.Combine(backup, "source", "empty.bin")).Length);
                    Assert.AreEqual("note", File.ReadAllText(Path.Combine(backup, "source", "sub", "note.txt")));
                    for (int i = 0; i < 60; i++)
                    {
                        string name = $"m{i:00}.txt";
                        Assert.AreEqual(File.ReadAllText(Path.Combine(source, "many", name)), File.ReadAllText(Path.Combine(backup, "source", "many", name)), $"{name} went up and came back whole");
                    }

                    Assert.AreEqual(0, Directory.GetFiles(backup, "*.shh-part", SearchOption.AllDirectories).Length, "no part here");
                    TimeSpan localGap = (File.GetLastWriteTimeUtc(Path.Combine(backup, "source", "big.bin")) - changed).Duration();
                    Assert.IsTrue(localGap <= TimeSpan.FromSeconds(2), $"the local changed time: {localGap}");
                    long remoteChanged = long.Parse(RemoteRun($"stat -c %Y '{remote}/source/big.bin'").Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    long gap = Math.Abs(remoteChanged - new DateTimeOffset(changed).ToUnixTimeSeconds());
                    Assert.IsTrue(gap <= 2, $"the server's changed time differs by {gap} s");

                    // A copy whose size is unknown (a row with no size, 0) reports
                    // seldom and never as finished early: progress is paced, so it
                    // costs at most one report per 200 ms plus two.
                    string unknownTarget = Path.Combine(_directory, "unknown-target");
                    Directory.CreateDirectory(unknownTarget);
                    var unknownQueue = new CopyQueue(new LocalFiles(), files);
                    int reports = 0;
                    unknownQueue.Progressed += _ => Interlocked.Increment(ref reports);
                    var unknownWatch = Stopwatch.StartNew();
                    CopyReport unknown = await RunCopyAsync(
                        unknownQueue,
                        [new CopyItem(CopyDirection.ToHere, $"{remote}/source", new FileEntry("big.bin", FileKind.File, 0, DateTime.UtcNow, false), unknownTarget)],
                        TimeSpan.FromSeconds(120));
                    unknownWatch.Stop();
                    int allowed = (int)(unknownWatch.Elapsed.TotalMilliseconds / 200) + 2;
                    string unknownCopy = Path.Combine(unknownTarget, "big.bin");
                    Assert.AreEqual(1, unknown.Copied, "it is copied once");
                    Assert.AreEqual(3 * 1024 * 1024, new FileInfo(unknownCopy).Length, "the whole 3 MB file is here");
                    Assert.AreEqual(Sha(Path.Combine(source, "big.bin")), Sha(unknownCopy), "its bytes are the original's");
                    Assert.IsTrue(
                        Volatile.Read(ref reports) <= allowed,
                        $"{Volatile.Read(ref reports)} reports in {unknownWatch.Elapsed.TotalMilliseconds:F0} ms: at most {allowed}");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    /// <summary>
    /// Small files copying side by side each measure their own speed: a file's
    /// clock starts when that file starts, not when its neighbour does
    /// (2026-12-10).
    /// </summary>
    [TestMethod]
    public async Task Small_files_report_their_own_speed()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        // 15 files of 200 KB each way at 1 MiB/s (30 were about 11 s; the
        // 2026-12-14 slow-test findings, B). Not smaller files: the relay can
        // pass a 50 KB burst at once, which would spoil the speed check.
        RemoteRun($"mkdir -p '{remote}/source' && for i in $(seq 1 15); do head -c 200000 /dev/zero > {remote}/source/f$i.bin; done");
        string here = Path.Combine(_directory, "here");
        Directory.CreateDirectory(here);
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var down = new CopyQueue(new LocalFiles(), files);
                    var downReports = new List<CopyProgress>();
                    down.Progressed += p =>
                    {
                        lock (downReports)
                        {
                            downReports.Add(p);
                        }
                    };
                    CopyReport downReport = await RunCopyAsync(
                        down,
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("source", FileKind.Folder, 0, DateTime.UtcNow, false), here)],
                        TimeSpan.FromSeconds(120));
                    Assert.AreEqual(15, downReport.Copied, downReport.Summary);
                    AssertSpeeds(downReports, download: true, "down");

                    RemoteRun($"mkdir -p '{remote}/uploaded'");
                    var up = new CopyQueue(new LocalFiles(), files);
                    var upReports = new List<CopyProgress>();
                    up.Progressed += p =>
                    {
                        lock (upReports)
                        {
                            upReports.Add(p);
                        }
                    };
                    CopyReport upReport = await RunCopyAsync(
                        up,
                        [new CopyItem(CopyDirection.ToServer, here, new FileEntry("source", FileKind.Folder, 0, DateTime.UtcNow, false), $"{remote}/uploaded")],
                        TimeSpan.FromSeconds(120));
                    Assert.AreEqual(15, upReport.Copied, upReport.Summary);
                    AssertSpeeds(upReports, download: false, "up");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }

        static void AssertSpeeds(List<CopyProgress> reports, bool download, string direction)
        {
            CopyProgress[] withBytes;
            lock (reports)
            {
                withBytes = [.. reports.Where(p => p.Done > 0)];
            }

            Assert.IsTrue(withBytes.Length >= 15, $"{direction}: {withBytes.Length} reports with bytes, at least one per file");
            foreach (CopyProgress p in withBytes)
            {
                if (download)
                {
                    // Reads wait for the wire, which the relay holds at 1 MiB/s, so
                    // a file's own average cannot be many times that; a file timed
                    // from a neighbour's start is.
                    Assert.IsTrue(
                        p.BytesPerSecond <= 3 * 1024 * 1024,
                        $"{direction} {p.Name}: done={p.Done} speed={p.BytesPerSecond:F0} B/s");
                    continue;
                }

                // An upload's bytes reach the connection faster than the wire (they
                // are buffered), so its own average can exceed the link; what holds
                // is the clock: a file cannot have been copying for longer than its
                // batch, and a file timed from the queue's start is (2026-12-10).
                double batchSeconds = p.BatchBytesPerSecond > 0 ? p.BatchDone / p.BatchBytesPerSecond : 0;
                Assert.IsTrue(
                    batchSeconds <= 0 || p.BytesPerSecond >= p.Done / batchSeconds,
                    $"{direction} {p.Name}: done={p.Done} speed={p.BytesPerSecond:F0} B/s against the batch's {p.BatchBytesPerSecond:F0} B/s over {batchSeconds:F2} s");
            }
        }
    }

    [TestMethod]
    public async Task Copying_skips_what_it_must()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/sub' && printf hello > '{remote}/ok.txt' && printf x > '{remote}/bad:name' && printf y > '{remote}/back\\slash' && ln -s sub '{remote}/link' && mkfifo '{remote}/pipe' && ln -s pipe '{remote}/pipe-link'");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "ok.txt"), "mine");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    CopyReport report = await RunCopyAsync(
                        queue,
                        [
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("ok.txt", FileKind.File, 5, DateTime.UtcNow, false), target),
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("bad:name", FileKind.File, 1, DateTime.UtcNow, false), target),
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("back\\slash", FileKind.File, 1, DateTime.UtcNow, false), target),
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("link", FileKind.Link, 0, DateTime.UtcNow, false), target),
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("pipe", FileKind.Other, 0, DateTime.UtcNow, false), target),
                            new CopyItem(CopyDirection.ToHere, remote, new FileEntry("pipe-link", FileKind.Link, 0, DateTime.UtcNow, false), target),
                        ],
                        TimeSpan.FromSeconds(20));
                    Assert.AreEqual(0, report.Copied, report.Summary);
                    Assert.AreEqual(6, report.Skipped.Count, report.Summary);
                    Assert.AreEqual("already there", report.Skipped.Single(problem => problem.Name == "ok.txt").Reason);
                    StringAssert.Contains(report.Skipped.Single(problem => problem.Name == "bad:name").Reason, "Windows cannot hold");
                    StringAssert.Contains(report.Skipped.Single(problem => problem.Name == "back\\slash").Reason, "Windows cannot hold");
                    Assert.AreEqual("a link to a folder", report.Skipped.Single(problem => problem.Name == "link").Reason);
                    Assert.AreEqual("not a file", report.Skipped.Single(problem => problem.Name == "pipe").Reason);
                    Assert.AreEqual("mine", File.ReadAllText(Path.Combine(target, "ok.txt")), "the existing file is untouched");
                    Assert.AreEqual("ok.txt", string.Join(",", Directory.GetFiles(target, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order()), "no other file was made");

                    // Between two folders of this PC, copied and moved: nothing there is replaced, and no
                    // original goes, one with the name of the copy's own part file neither.
                    string from = Path.Combine(_directory, "from");
                    Directory.CreateDirectory(from);
                    File.WriteAllText(Path.Combine(from, "ok.txt"), "other");
                    File.WriteAllText(Path.Combine(from, "x.shh-part"), "part");
                    foreach (FileWork work in new[] { FileWork.Copy, FileWork.Move })
                    {
                        CopyReport here = await RunCopyAsync(
                            queue,
                            [
                                new CopyItem(CopyDirection.OnThisPc, from, LocalFiles.Entry(Path.Combine(from, "ok.txt"))!, target, Work: work),
                                new CopyItem(CopyDirection.OnThisPc, from, LocalFiles.Entry(Path.Combine(from, "x.shh-part"))!, target, "x", Work: work),
                                new CopyItem(CopyDirection.OnThisPc, from, LocalFiles.Entry(Path.Combine(from, "x.shh-part"))!, target, Work: work),
                            ],
                            TimeSpan.FromSeconds(20));
                        Assert.AreEqual(3, here.Skipped.Count, $"{work}: {here.Summary}");
                        Assert.AreEqual("mine", File.ReadAllText(Path.Combine(target, "ok.txt")), $"{work}: the file there stays");
                        Assert.AreEqual("other", File.ReadAllText(Path.Combine(from, "ok.txt")), $"{work}: and so does the original");
                        Assert.AreEqual("part", File.ReadAllText(Path.Combine(from, "x.shh-part")), $"{work}: and the one named as a part");
                    }

                    // A save whose file on the server changed while it waited in the queue does not replace it. Another
                    // owner's file, which is written in place: there nothing looks a second time, right before a rename.
                    await FixtureHost.RunBashAsync($"sudo -n sh -c 'printf theirs > {remote}/theirs.txt && chmod 666 {remote}/theirs.txt'");
                    FileEntry theirs = (await files.ListAsync(remote)).Single(entry => entry.Name == "theirs.txt");
                    CopyReport late = await RunCopyAsync(
                        queue,
                        [
                            new CopyItem(CopyDirection.ToServer, from, LocalFiles.Entry(Path.Combine(from, "ok.txt"))!, remote, "theirs.txt",
                                Overwrite: true, Expected: (theirs.Size, theirs.Changed.AddSeconds(-1))),
                        ],
                        TimeSpan.FromSeconds(20));
                    Assert.AreEqual("theirs", RemoteRun($"cat '{remote}/theirs.txt'"), $"the other one's text stays: {late.Summary}");
                    Assert.AreEqual("it changed on the server while the save was on its way", late.Failed.Single().Reason, late.Summary);
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_planted_part_file_is_not_followed()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}' && printf safe > '{remote}/victim.txt' && ln -s victim.txt '{remote}/up.txt.shh-part'");
        string local = Path.Combine(_directory, "local");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "up.txt"), "hello");
        // No editor starts: the app writes down what it would have opened.
        Environment.SetEnvironmentVariable("SSH_OPEN_EDITOR", Path.Combine(_directory, "opened.txt"));
        Environment.SetEnvironmentVariable("SSH_EDIT_DIR", Path.Combine(_directory, "edit"));
        try
        {
            Assert.AreEqual("safe", RemoteRun($"cat '{remote}/victim.txt'"), "the fixture made the victim");
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    CopyReport report = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 5, DateTime.UtcNow, false), remote)],
                        TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, report.Copied, report.Summary);
                    Assert.AreEqual("safe", RemoteRun($"cat '{remote}/victim.txt'"), $"the link's target is untouched: {RemoteRun($"ls -l '{remote}'")}");
                    Assert.AreEqual("hello", RemoteRun($"cat '{remote}/up.txt'"), "the copy is whole");
                    Assert.AreEqual(string.Empty, RemoteRun($"find '{remote}' -name '*.shh-part'"));

                    // Nor by a copy over a file that is there.
                    File.WriteAllText(Path.Combine(local, "up.txt"), "again");
                    RemoteRun($"ln -s victim.txt '{remote}/up.txt.shh-part'");
                    CopyReport over = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 5, DateTime.UtcNow, false), remote, Overwrite: true)],
                        TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, over.Copied, over.Summary);
                    Assert.AreEqual("safe again", RemoteRun($"cat '{remote}/victim.txt'; printf ' '; cat '{remote}/up.txt'"), "the link's target is untouched, the file replaced");

                    // A file that became a link while it was edited is not saved through it.
                    using var edits = new ServerEdits(() => Task.FromResult((files, queue)), "fixture");
                    await edits.OpenAsync(remote, (await files.ListAsync(remote)).Single(entry => entry.Name == "up.txt"));
                    string copy = File.ReadAllLines(Path.Combine(_directory, "opened.txt")).Single().Split('\t')[1];
                    RemoteRun($"rm '{remote}/up.txt' && ln -s victim.txt '{remote}/up.txt'");
                    File.WriteAllText(copy, "edited");
                    Assert.IsFalse(await edits.SaveUnsentAsync(), "the save says that it did not go");
                    Assert.AreEqual("it is a link now", edits.FailedSaves.Single().Reason);
                    Assert.AreEqual("safe", RemoteRun($"cat '{remote}/victim.txt'"), "the edit did not go through the link");
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SSH_OPEN_EDITOR", null);
            Environment.SetEnvironmentVariable("SSH_EDIT_DIR", null);
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_cut_copy_leaves_no_whole_file()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        // 2.5 MB cut at 1 MB at 1 MiB/s (5 MB cut at 2 MB was ~12 s with the
        // restart's whole copy; the 2026-12-14 slow-test findings, B). Random:
        // zeros would hide a hole or bytes at the wrong place.
        RemoteRun($"mkdir -p '{remote}' && head -c 2500000 /dev/urandom > '{remote}/big.bin'");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        long partLength = 0;
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p =>
                    {
                        if (p.Done >= 1_000_000)
                        {
                            started.TrySetResult();
                        }
                    };
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += report => finished.TrySetResult(report);
                    _ = queue.Add([new CopyItem(CopyDirection.ToHere, remote, new FileEntry("big.bin", FileKind.File, 2500000, DateTime.UtcNow, false), target)]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    relay.Drop();
                    CopyReport report = await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual(1, report.Failed.Count, report.Summary);
                    Assert.AreEqual(
                        string.Empty,
                        string.Join(",", Directory.GetFiles(target, "*", SearchOption.AllDirectories)
                            .Where(path => !path.EndsWith(".shh-part", StringComparison.Ordinal))
                            .Select(Path.GetFileName)),
                        "no whole file");
                    string[] parts = Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories);
                    Assert.AreEqual(1, parts.Length, "the cut part is kept");
                    Assert.AreEqual("big.bin.shh-part", Path.GetFileName(parts[0]), "the target holds the part");
                    partLength = new FileInfo(parts[0]).Length;
                    Assert.IsTrue(partLength is > 0 and < 2500000, $"the part is cut short: {partLength} bytes");
                }
            }

            // Through a slow link again, the same file continues from the part.
            CopyProgress resumed = await CopySlowAsync();
            Assert.IsTrue(resumed.Done >= partLength, $"it continued: the first event had {resumed.Done} bytes, the part {partLength}");
            string whole = Path.Combine(target, "big.bin");
            Assert.AreEqual(2500000, new FileInfo(whole).Length, "the whole file");
            Assert.AreEqual(RemoteRun($"sha256sum '{remote}/big.bin' | cut -d' ' -f1").Trim().ToUpperInvariant(), Sha(whole), "the bytes are the server's");
            Assert.AreEqual(0, Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories).Length, "no part is left");

            // The part of another file of that size and time, as files from one archive have, is not gone on with.
            File.WriteAllText(whole + ".shh-part", new string('A', 1_000_000));
            File.SetLastWriteTimeUtc(whole + ".shh-part", File.GetLastWriteTimeUtc(whole));
            File.Delete(whole);
            _ = await CopySlowAsync();
            Assert.AreEqual(RemoteRun($"sha256sum '{remote}/big.bin' | cut -d' ' -f1").Trim().ToUpperInvariant(), Sha(whole), "no byte of the other file");

            // A cut whose source changed on the server starts over and replaces the part.
            File.Delete(whole);
            CopyReport cut = await CutAsync(
                new CopyItem(CopyDirection.ToHere, remote, new FileEntry("big.bin", FileKind.File, 2500000, DateTime.UtcNow, false), target),
                at: 1_000_000,
                new ContinuedUploads());
            Assert.AreEqual(1, cut.Failed.Count, cut.Summary);
            string[] cutParts = Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories);
            Assert.AreEqual(1, cutParts.Length, "the second cut keeps its part");
            long cutLength = new FileInfo(cutParts[0]).Length;
            RemoteRun($"touch '{remote}/big.bin'");
            CopyProgress restarted = await CopySlowAsync();
            Assert.IsTrue(restarted.Done < cutLength, $"it started over: the first event had {restarted.Done} bytes, the part {cutLength}");
            Assert.AreEqual(2500000, new FileInfo(whole).Length, "the whole file after a restart");
            Assert.AreEqual(RemoteRun($"sha256sum '{remote}/big.bin' | cut -d' ' -f1").Trim().ToUpperInvariant(), Sha(whole), "the bytes after a restart");
            Assert.AreEqual(0, Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories).Length, "no part after a restart");

            // Another owner's file is written in place: cut, the report says that half a file is left there, not only
            // that the connection went, and the tab remembers which.
            await FixtureHost.RunBashAsync($"sudo -n sh -c 'printf old > {remote}/theirs.bin && chmod 666 {remote}/theirs.bin'");
            var uploads = new ContinuedUploads();
            CopyReport inPlace = await CutAsync(
                new CopyItem(CopyDirection.ToServer, target, LocalFiles.Entry(whole)!, remote, "theirs.bin", Overwrite: true),
                at: 1_000_000,
                uploads);
            Assert.AreEqual("incomplete on the server", inPlace.Failed.Single().Reason, inPlace.Summary);
            Assert.IsTrue(uploads.IsHalf($"{remote}/theirs.bin"), "the half file is remembered");
            Assert.AreEqual("root", RemoteRun($"stat -c %U '{remote}/theirs.bin'").Trim(), "it was written in place");
            Assert.IsTrue(long.Parse(RemoteRun($"stat -c %s '{remote}/theirs.bin'").Trim(), System.Globalization.CultureInfo.InvariantCulture) is > 3 and < 2500000, "and is half");
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }

        async Task<CopyProgress> CopySlowAsync()
        {
            await using var copyRelay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
            string[] copyKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string copyHosts = NewKnownHostsPath($"[127.0.0.1]:{copyRelay.Port} {copyKey[0]} {copyKey[1]}\n");
            (Session copySession, _) = await OpenShellAsync(copyRelay.Port, KeyAuth("client_ed25519"), knownHosts: copyHosts, host: "127.0.0.1");
            await using (copySession)
            {
                RemoteFiles copyFiles = copySession.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (copyFiles)
                {
                    var queue = new CopyQueue(new LocalFiles(), copyFiles);
                    var first = new TaskCompletionSource<CopyProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p => first.TrySetResult(p);
                    CopyReport copy = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("big.bin", FileKind.File, 5000000, DateTime.UtcNow, false), target)],
                        TimeSpan.FromSeconds(120));
                    Assert.AreEqual(1, copy.Copied, copy.Summary);
                    return await first.Task.WaitAsync(TimeSpan.FromSeconds(30));
                }
            }
        }

        async Task<CopyReport> CutAsync(CopyItem item, long at, ContinuedUploads uploads)
        {
            await using var cutRelay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
            string[] key = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string hosts = NewKnownHostsPath($"[127.0.0.1]:{cutRelay.Port} {key[0]} {key[1]}\n");
            (Session cutSession, _) = await OpenShellAsync(cutRelay.Port, KeyAuth("client_ed25519"), knownHosts: hosts, host: "127.0.0.1");
            await using (cutSession)
            {
                RemoteFiles cutFiles = cutSession.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (cutFiles)
                {
                    var queue = new CopyQueue(new LocalFiles(), cutFiles, uploads);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p =>
                    {
                        if (p.Done >= at)
                        {
                            started.TrySetResult();
                        }
                    };
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += r => finished.TrySetResult(r);
                    _ = queue.Add([item]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    cutRelay.Drop();
                    return await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
                }
            }
        }
    }

    /// <summary>
    /// A download compares the bytes it wrote with the server's size at the
    /// start and again at the end: a file cut short on the server fails as
    /// changed, and its part is removed (2026-12-10).
    /// </summary>
    [TestMethod]
    public async Task A_file_that_shrinks_during_a_download_fails()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}' && head -c 5000000 /dev/zero > '{remote}/big.bin'");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += _ => started.TrySetResult();
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += report => finished.TrySetResult(report);
                    _ = queue.Add([new CopyItem(CopyDirection.ToHere, remote, new FileEntry("big.bin", FileKind.File, 5000000, DateTime.UtcNow, false), target)]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    // Below the 5 MB it started at, so the file shrinks and the
                    // download meets the short read its name says (round 4's
                    // vet, V34-7: K-20's smaller file had made this grow).
                    RemoteRun($"truncate -s 2000000 '{remote}/big.bin'");
                    CopyReport report = await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual(1, report.Failed.Count, report.Summary);
                    StringAssert.Contains(report.Failed[0].Reason, "it changed during the copy");
                    Assert.AreEqual(
                        string.Empty,
                        string.Join(",", Directory.GetFiles(target, "*", SearchOption.AllDirectories).Select(Path.GetFileName)),
                        "no whole file and no part");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    /// <summary>
    /// A small download takes its start from the listing: an open and one stat.
    /// A listing the file no longer matches costs one more copy with the server's
    /// size at the start, never a failure (PLAN.md 7.1, 2026-12-17).
    /// </summary>
    [TestMethod]
    public async Task A_small_download_takes_its_start_from_the_listing()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}' && printf one > '{remote}/small.txt'");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);

                    // the lines inside, in order:
                    FileEntry listed = (await files.ListAsync(remote)).Single(entry => entry.Name == "small.txt");

                    // A part here (one that cannot continue) takes today's stat first.
                    File.WriteAllBytes(Path.Combine(target, "small.txt.shh-part"), [0x78]);
                    int requests = queue.ServerRequests;
                    CopyReport withPart = await RunCopyAsync(queue, [new CopyItem(CopyDirection.ToHere, remote, listed, target)], TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, withPart.Copied, withPart.Summary);
                    Assert.AreEqual(3, queue.ServerRequests - requests, "a part here takes today's stat");
                    File.Delete(Path.Combine(target, "small.txt"));

                    requests = queue.ServerRequests;
                    CopyReport copy = await RunCopyAsync(queue, [new CopyItem(CopyDirection.ToHere, remote, listed, target)], TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, copy.Copied, copy.Summary);
                    Assert.AreEqual("one", File.ReadAllText(Path.Combine(target, "small.txt")), "the server's bytes");
                    Assert.AreEqual(2, queue.ServerRequests - requests, "a listed small file costs an open and one stat");

                    // The file changes after it was listed: the same old entry copies the new file.
                    RemoteRun($"printf 'two and more' > '{remote}/small.txt'");
                    File.Delete(Path.Combine(target, "small.txt"));
                    requests = queue.ServerRequests;
                    CopyReport stale = await RunCopyAsync(queue, [new CopyItem(CopyDirection.ToHere, remote, listed, target)], TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, stale.Copied, stale.Summary);
                    Assert.AreEqual(0, stale.Failed.Count, stale.Summary);
                    Assert.AreEqual("two and more", File.ReadAllText(Path.Combine(target, "small.txt")), "the server's file now, whole");
                    Assert.AreEqual(5, queue.ServerRequests - requests, "an old listing costs one more copy: open and stat, then stat, open, stat");
                    Assert.AreEqual(0, Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories).Length, "no part is left");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    /// <summary>
    /// An upload cut by a dropped connection keeps its server part, and the next
    /// upload of the same file through the same remembered list continues it
    /// (2026-12-10).
    /// </summary>
    [TestMethod]
    public async Task A_cut_upload_continues_where_it_stopped()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "big.bin");
        byte[] bytes = new byte[5000000];
        Random.Shared.NextBytes(bytes); // zeros would hide a hole or bytes at the wrong place
        File.WriteAllBytes(local, bytes);
        var continued = new ContinuedUploads();
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files, continued);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p =>
                    {
                        if (p.Done >= 2_000_000)
                        {
                            started.TrySetResult();
                        }
                    };
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += r => finished.TrySetResult(r);
                    _ = queue.Add([new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("big.bin", FileKind.File, 5000000, DateTime.UtcNow, false), remote)]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    relay.Drop();
                    CopyReport cut = await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual(1, cut.Failed.Count, cut.Summary);
                }
            }

            Assert.AreEqual("big.bin.shh-part", RemoteRun($"ls '{remote}'").Trim(), "the part stays on the server");
            long partLength = long.Parse(
                RemoteRun($"stat -c %s '{remote}/big.bin.shh-part'").Trim(),
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.IsTrue(partLength is > 0 and < 5000000, $"the part is cut short: {partLength} bytes");

            await using var resumeRelay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
            string[] resumeKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string resumeHosts = NewKnownHostsPath($"[127.0.0.1]:{resumeRelay.Port} {resumeKey[0]} {resumeKey[1]}\n");
            (Session direct, _) = await OpenShellAsync(resumeRelay.Port, KeyAuth("client_ed25519"), knownHosts: resumeHosts, host: "127.0.0.1");
            await using (direct)
            {
                RemoteFiles files = direct.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files, continued);
                    var first = new TaskCompletionSource<CopyProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p => first.TrySetResult(p);
                    CopyReport copy = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("big.bin", FileKind.File, 5000000, DateTime.UtcNow, false), remote)],
                        TimeSpan.FromSeconds(120));
                    Assert.AreEqual(1, copy.Copied, copy.Summary);
                    CopyProgress resumed = await first.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    // It goes on 1 MiB before the last byte the server confirmed; one from the start would have some 260,000 here.
                    Assert.IsTrue(resumed.Done >= partLength - 1_500_000, $"it continued: the first event had {resumed.Done} bytes, the part {partLength}");
                    Assert.IsTrue(
                        resumeRelay.ToUpstream < 5000000,
                        $"only the rest of the file went up: {resumeRelay.ToUpstream} bytes for a 5,000,000-byte file after a {partLength}-byte part");
                    Assert.AreEqual(Sha(local), RemoteRun($"sha256sum '{remote}/big.bin' | cut -d' ' -f1").Trim().ToUpperInvariant(), "the bytes are the local file's");
                    Assert.AreEqual(string.Empty, RemoteRun($"find '{remote}' -name '*.shh-part'"), "no part is left");

                    // A local file that changes while it is sent fails the item
                    // and leaves the server's previous file (vetting F-10).
                    string changing = Path.Combine(_directory, "changing.bin");
                    // 1.5 MB, not 4: the change at 512 KB still falls mid-file, and
                    // the whole file is sent before it is found (the 2026-12-14
                    // slow-test findings, B).
                    File.WriteAllBytes(changing, new byte[1_500_000]);
                    RemoteRun($"printf previous > '{remote}/changing.bin'");
                    var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p =>
                    {
                        if (p.Done >= 512 * 1024)
                        {
                            changed.TrySetResult();
                        }
                    };
                    var changeFinished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += r => changeFinished.TrySetResult(r);
                    _ = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("changing.bin", FileKind.File, 1_500_000, DateTime.UtcNow, false), remote, Overwrite: true)]);
                    await changed.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    File.SetLastWriteTimeUtc(changing, DateTime.UtcNow.AddMinutes(1));
                    CopyReport changedReport = await changeFinished.Task.WaitAsync(TimeSpan.FromSeconds(120));
                    Assert.AreEqual(1, changedReport.Failed.Count, $"an upload whose source changed fails: {changedReport.Summary}");
                    StringAssert.Contains(changedReport.Failed[0].Reason, "changed during the copy", changedReport.Summary);
                    Assert.AreEqual("previous", RemoteRun($"cat '{remote}/changing.bin'").Trim(), "the server's previous file is unchanged");

                    // A new file whose source changes must leave no part either:
                    // there is no previous destination to keep (T67-8).
                    string newLocal = Path.Combine(_directory, "new-changing.bin");
                    File.WriteAllBytes(newLocal, new byte[1_500_000]);
                    var newChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p =>
                    {
                        if (p.Done >= 512 * 1024)
                        {
                            newChanged.TrySetResult();
                        }
                    };
                    var newFinished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += r => newFinished.TrySetResult(r);
                    _ = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("new-changing.bin", FileKind.File, 1_500_000, DateTime.UtcNow, false), remote)]);
                    await newChanged.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    File.SetLastWriteTimeUtc(newLocal, DateTime.UtcNow.AddMinutes(1));
                    CopyReport newReport = await newFinished.Task.WaitAsync(TimeSpan.FromSeconds(120));
                    Assert.AreEqual(1, newReport.Failed.Count, $"a new file whose source changed fails: {newReport.Summary}");
                    Assert.AreEqual(
                        string.Empty,
                        RemoteRun($"find '{remote}' -name 'new-changing.bin*'"),
                        "a new file whose source changed leaves no part");

                    // What somebody else saves while an edit's save goes up is not overwritten: it asks.
                    Environment.SetEnvironmentVariable("SSH_OPEN_EDITOR", Path.Combine(_directory, "opened.txt"));
                    Environment.SetEnvironmentVariable("SSH_EDIT_DIR", Path.Combine(_directory, "edit"));
                    var asked = new List<string>();
                    using var edits = new ServerEdits(() => Task.FromResult((files, queue)), "fixture")
                    {
                        Ask = (question, _) =>
                        {
                            asked.Add(question);
                            return Task.FromResult(false);
                        },
                    };
                    await edits.OpenAsync(remote, (await files.ListAsync(remote)).Single(entry => entry.Name == "changing.bin"));
                    var goesUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += p =>
                    {
                        if (p.Done >= 256 * 1024)
                        {
                            goesUp.TrySetResult();
                        }
                    };
                    File.WriteAllBytes(File.ReadAllLines(Path.Combine(_directory, "opened.txt")).Single().Split('\t')[1], new byte[2_500_000]);
                    Task<bool> save = edits.SaveUnsentAsync();
                    await goesUp.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    RemoteRun($"printf 'somebody else' > '{remote}/changing.bin'");
                    Assert.IsFalse(await save, "the user's Cancel saves nothing");
                    Assert.AreEqual("changing.bin changed on fixture since it was opened here · replace it with your copy?", string.Join("|", asked));
                    Assert.AreEqual("somebody else", RemoteRun($"cat '{remote}/changing.bin'"), "the other one's text is still there");
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SSH_OPEN_EDITOR", null);
            Environment.SetEnvironmentVariable("SSH_EDIT_DIR", null);
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_stopped_copy_leaves_nothing()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "local");
        Directory.CreateDirectory(local);
        File.WriteAllBytes(Path.Combine(local, "big.bin"), new byte[20000000]);
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += _ => started.TrySetResult();
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += report => finished.TrySetResult(report);
                    _ = queue.Add([new CopyItem(CopyDirection.ToServer, local, new FileEntry("big.bin", FileKind.File, 20000000, DateTime.UtcNow, false), remote)]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    queue.Stop();
                    CopyReport report = await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.IsTrue(report.Stopped, report.Summary);
                    Assert.AreEqual(string.Empty, RemoteRun($"find '{remote}' -mindepth 1"), "the server folder is empty");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    [DataRow(CopyDirection.ToHere)]
    [DataRow(CopyDirection.ToServer)]
    public async Task Typing_stays_quick_during_a_copy(CopyDirection direction)
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 512 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "local");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(target);
        if (direction == CopyDirection.ToHere)
        {
            RemoteRun($"head -c 6291456 /dev/zero > '{remote}/big.bin'");
        }
        else
        {
            File.WriteAllBytes(Path.Combine(local, "big.bin"), new byte[6291456]);
        }

        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, ShellCapture output) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += _ => started.TrySetResult();
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += report => finished.TrySetResult(report);
                    CopyItem item = direction == CopyDirection.ToHere
                        ? new CopyItem(CopyDirection.ToHere, remote, new FileEntry("big.bin", FileKind.File, 6291456, DateTime.UtcNow, false), target)
                        : new CopyItem(CopyDirection.ToServer, local, new FileEntry("big.bin", FileKind.File, 6291456, DateTime.UtcNow, false), remote);
                    _ = queue.Add([item]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));

                    // The plan's window: from two seconds in, fifteen answers are timed.
                    await Task.Delay(2000);
                    var times = new List<double>();
                    for (int i = 0; i < 15; i++)
                    {
                        var watch = Stopwatch.StartNew();
                        await WriteAsync(session, $"echo t{i}$((1+1))\r");
                        Assert.IsTrue(await output.WaitForAsync($"t{i}2", TimeSpan.FromSeconds(10)), output.Text);
                        times.Add(watch.Elapsed.TotalMilliseconds);
                    }

                    times.Sort();
                    Console.WriteLine($"typing {direction}: {string.Join(",", times.Select(time => time.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))}");
                    Assert.IsTrue(times[7] < 600, $"the median answer: {times[7]:0} ms; {string.Join(",", times.Select(time => time.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))}");
                    Assert.IsTrue(queue.IsRunning, "the copy was still running");
                    queue.Stop();
                    await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_folder_cannot_leave_its_target()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        string target = Path.Combine(_directory, "target");
        string escapedName = "..\\escaped";
        string absoluteName = Path.Combine(_directory, "absolute");
        RemoteRun($"mkdir -p '{remote}/pack' '{remote}/pack/{escapedName}' '{remote}/pack/{absoluteName}' && printf ok > '{remote}/pack/ok.txt' && printf in > '{remote}/pack/{escapedName}/in.txt' && printf abs > '{remote}/pack/{absoluteName}/f.txt'");
        Directory.CreateDirectory(target);
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    CopyReport report = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("pack", FileKind.Folder, 0, DateTime.UtcNow, false), target)],
                        TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, report.Copied, report.Summary);
                    Assert.AreEqual("ok", File.ReadAllText(Path.Combine(target, "pack", "ok.txt")), "the good file is there");
                    string[] skipped = report.Skipped.Select(problem => problem.Name).Order(StringComparer.Ordinal).ToArray();
                    Assert.AreEqual(
                        string.Join("|", new[] { $"pack/{escapedName}", $"pack/{absoluteName}" }.Order(StringComparer.Ordinal)),
                        string.Join("|", skipped),
                        report.Summary);
                    Assert.IsTrue(report.Skipped.All(problem => problem.Reason.Contains("Windows cannot hold", StringComparison.Ordinal)), report.Summary);
                    Assert.IsFalse(Directory.Exists(Path.Combine(_directory, "escaped")), "nothing outside the target");
                    Assert.IsFalse(Directory.Exists(Path.Combine(target, "escaped")), "no escaped folder in the target");
                    Assert.IsFalse(Directory.Exists(absoluteName), "no absolute folder");

                    var alone = new CopyQueue(new LocalFiles(), files);
                    CopyReport one = await RunCopyAsync(
                        alone,
                        [new CopyItem(CopyDirection.ToHere, $"{remote}/pack", new FileEntry(escapedName, FileKind.Folder, 0, DateTime.UtcNow, false), target)],
                        TimeSpan.FromSeconds(30));
                    Assert.AreEqual(0, one.Copied, one.Summary);
                    Assert.AreEqual(1, one.Skipped.Count, one.Summary);
                    Assert.AreEqual(escapedName, one.Skipped[0].Name);
                    Assert.IsFalse(Directory.Exists(Path.Combine(_directory, "escaped")), "the folder copied by itself stays out too");
                    Assert.IsFalse(Directory.Exists(Path.Combine(target, "escaped")), "neither in the target");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_full_disk_ends_the_copy()
    {
        RequireFixture();
        using var key = new PrivateKeyFile(KeyPath("client_ed25519"));
        using var ssh = new SshClient(TestHost, ModernPort, PasswordUser, key);
        ssh.Connect();
        using SftpClient files = ssh.OpenSftpClient();
        files.LiteralPaths = true;
        using var source = new MemoryStream(new byte[8 * 1024 * 1024]);
        long confirmed = 0;
        bool stopped = false;
        using var signal = new SemaphoreSlim(0);
        using var paced = new PacedStream(source, () => 64 * 1024, () => confirmed, () => stopped, signal);
        var watch = Stopwatch.StartNew();
        Task upload = files.UploadFileAsync(paced, "/dev/full", canOverride: true);
        await Assert.ThrowsAsync<SshException>(async () => await upload.WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(20), $"the refused write ended the copy in {watch.Elapsed.TotalSeconds:0.0} s");
    }

    [TestMethod]
    public async Task One_failure_does_not_end_the_folder()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/pack' && printf a > '{remote}/pack/a.txt' && printf b > '{remote}/pack/b.txt' && chmod 000 '{remote}/pack/b.txt' && printf c > '{remote}/pack/c.txt'");

        // Folders whose files go beside each other: what fails in the first is told, and tried again, there.
        RemoteRun($"cd '{remote}/pack' && for d in d1 d2 d3; do mkdir $d && printf $d > $d/same.txt; done && chmod 000 d1/same.txt");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    CopyReport report = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("pack", FileKind.Folder, 0, DateTime.UtcNow, false), target, Overwrite: true)],
                        TimeSpan.FromSeconds(30));
                    Assert.AreEqual(4, report.Copied, report.Summary);
                    Assert.AreEqual("pack/b.txt,pack/d1/same.txt", string.Join(',', report.Failed.Select(problem => problem.Name).Order(StringComparer.Ordinal)), report.Summary);
                    Assert.AreEqual("d2 d3", File.ReadAllText(Path.Combine(target, "pack", "d2", "same.txt")) + " " + File.ReadAllText(Path.Combine(target, "pack", "d3", "same.txt")), "the folders after it");
                    Assert.AreEqual("a", File.ReadAllText(Path.Combine(target, "pack", "a.txt")), "the file before the failure");
                    Assert.AreEqual("c", File.ReadAllText(Path.Combine(target, "pack", "c.txt")), "the file after it");
                    Assert.IsFalse(File.Exists(Path.Combine(target, "pack", "b.txt")), "the refused file is not there");

                    // Try Again asks about a file that has come there meanwhile, although the copy was to replace what is there.
                    RemoteRun($"chmod 644 '{remote}/pack/b.txt' '{remote}/pack/d1/same.txt'");
                    File.WriteAllText(Path.Combine(target, "pack", "b.txt"), "somebody's own");
                    int asked = 0;
                    queue.AskExisting = (_, _) =>
                    {
                        asked++;
                        return Task.FromResult(ExistingAnswer.Skip);
                    };
                    var again = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += again.SetResult;
                    queue.AddAgain(report.NotCome);
                    report = await again.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, asked, report.Summary);
                    Assert.AreEqual("somebody's own", File.ReadAllText(Path.Combine(target, "pack", "b.txt")), "it is not replaced on the old choice");
                    Assert.AreEqual(1, report.Copied, report.Summary);
                    Assert.AreEqual("d1", File.ReadAllText(Path.Combine(target, "pack", "d1", "same.txt")), "the other one came to its own folder");
                }
            }
        }
        finally
        {
            RemoteRun($"chmod 644 '{remote}/pack/b.txt'; rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_stopped_folder_opens_nothing_more()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        string makePack = $"mkdir -p '{remote}/pack' && for i in $(seq 1 200); do head -c 102400 /dev/zero > \"{remote}/pack/f$i.bin\"; done";
        RemoteRun(makePack);
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(target);
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += _ => started.TrySetResult();
                    var finished = new TaskCompletionSource<CopyReport>(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += report => finished.TrySetResult(report);
                    _ = queue.Add([new CopyItem(CopyDirection.ToHere, remote, new FileEntry("pack", FileKind.Folder, 0, DateTime.UtcNow, false), target)]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    queue.Stop();
                    CopyReport report = await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.IsTrue(report.Stopped, report.Summary);
                    Assert.AreEqual(0, Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories).Length, "no part is left here");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_stopped_queue_is_empty()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "local");
        Directory.CreateDirectory(local);
        File.WriteAllBytes(Path.Combine(local, "big1.bin"), new byte[20000000]);
        File.WriteAllBytes(Path.Combine(local, "big2.bin"), new byte[20000000]);
        File.WriteAllText(Path.Combine(local, "small.txt"), "small");
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += _ => started.TrySetResult();
                    Task<CopyReport> first = queue.Add(
                    [
                        new CopyItem(CopyDirection.ToServer, local, new FileEntry("big1.bin", FileKind.File, 20000000, DateTime.UtcNow, false), remote),
                        new CopyItem(CopyDirection.ToServer, local, new FileEntry("big2.bin", FileKind.File, 20000000, DateTime.UtcNow, false), remote),
                    ]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    queue.Stop();
                    CopyReport stopped = await first.WaitAsync(TimeSpan.FromSeconds(10));
                    Assert.IsTrue(stopped.Stopped, stopped.Summary);

                    CopyReport second = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("small.txt", FileKind.File, 5, DateTime.UtcNow, false), remote)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, second.Copied, second.Summary);
                    Assert.AreEqual("small.txt", RemoteRun($"ls -A '{remote}'").Trim(), "only the file added after the stop arrived");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Two_batches_have_their_own_reports()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "local");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "one.txt"), "one");
        File.WriteAllText(Path.Combine(local, "two.txt"), "two");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var finished = new List<CopyReport>();
                    var allDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Finished += report =>
                    {
                        lock (finished)
                        {
                            finished.Add(report);
                        }

                        allDone.TrySetResult();
                    };
                    Task<CopyReport> one = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("one.txt", FileKind.File, 3, DateTime.UtcNow, false), remote)]);
                    Task<CopyReport> two = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("two.txt", FileKind.File, 3, DateTime.UtcNow, false), remote)]);
                    CopyReport first = await one.WaitAsync(TimeSpan.FromSeconds(30));
                    CopyReport second = await two.WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, first.Copied, first.Summary);
                    Assert.AreEqual(1, second.Copied, second.Summary);
                    await allDone.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    lock (finished)
                    {
                        Assert.AreEqual(1, finished.Count, "one finished for the whole queue");
                        Assert.AreEqual(2, finished[0].Copied, finished[0].Summary);
                    }

                    Assert.AreEqual("one.txt,two.txt", RemoteRun($"ls -A '{remote}'").Trim().Replace("\n", ",", StringComparison.Ordinal), "both arrived");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_replaced_file_s_part_has_its_mode_from_the_start()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        // 200: stricter than any umask, so the part's own mode cannot pass by luck.
        RemoteRun($"mkdir -p '{remote}' && printf old > '{remote}/secret.txt' && chmod 200 '{remote}/secret.txt'");
        const int Size = 32 * 1024 * 1024;
        File.WriteAllBytes(Path.Combine(_directory, "secret.txt"), new byte[Size]);
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    string? seen = null;
                    queue.Progressed += _ =>
                    {
                        if (seen is null)
                        {
                            string mode = RemoteRun($"stat -c %a '{remote}/secret.txt.shh-part'", mayFail: true).Trim();
                            seen = mode.Length > 0 ? mode : null;
                        }
                    };
                    var item = new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("secret.txt", FileKind.File, Size, DateTime.UtcNow, false), remote, Overwrite: true);
                    CopyReport first = await queue.Add([item]).WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual(1, first.Copied, first.Summary);
                    Assert.AreEqual("200", seen, "the part never has more permissions than the file it replaces");
                    Assert.AreEqual("200", RemoteRun($"stat -c %a '{remote}/secret.txt'").Trim(), "the file keeps its mode");

                    RemoteRun($"chmod 4700 '{remote}/secret.txt'");
                    CopyReport again = await queue.Add([item]).WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual(1, again.Copied, again.Summary);
                    Assert.AreEqual("4700", RemoteRun($"stat -c %a '{remote}/secret.txt'").Trim(), "a setuid file keeps its bit: the mode is set again after the upload");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_typed_copy_replaces()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        string local = Path.Combine(_directory, "local");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(local, "up.txt"), "new");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    RemoteRun($"mkdir -p '{remote}'");

                    // A new small file: four requests (check, upload, time, rename), not six.
                    File.WriteAllText(Path.Combine(local, "fresh.txt"), "f");
                    int requests = queue.ServerRequests;
                    CopyReport fresh = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("fresh.txt", FileKind.File, 1, DateTime.UtcNow, false), remote)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, fresh.Copied, fresh.Summary);
                    Assert.AreEqual("f", RemoteRun($"cat '{remote}/fresh.txt'").Trim(), "the new file is on the server");
                    Assert.AreEqual(4, queue.ServerRequests - requests, "a new small file costs four requests");

                    RemoteRun($"printf stale > '{remote}/again.txt.shh-part'");
                    File.WriteAllText(Path.Combine(local, "again.txt"), "a");
                    int beforeAgain = queue.ServerRequests;
                    CopyReport again = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("again.txt", FileKind.File, 1, DateTime.UtcNow, false), remote)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, again.Copied, again.Summary);
                    Assert.AreEqual("a", RemoteRun($"cat '{remote}/again.txt'").Trim(), "a stale part is replaced");
                    Assert.AreEqual(6, queue.ServerRequests - beforeAgain, "a stale part costs a delete and a second upload");

                    RemoteRun($"printf old > '{remote}/up.txt' && chmod 640 '{remote}/up.txt'");
                    var replaceReports = new List<CopyProgress>();
                    queue.Progressed += p =>
                    {
                        lock (replaceReports)
                        {
                            replaceReports.Add(p);
                        }
                    };
                    CopyReport there = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), remote, Overwrite: true)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, there.Copied, there.Summary);
                    lock (replaceReports)
                    {
                        Assert.IsTrue(replaceReports.Any(p => p.Name == "up.txt" && p.ToFolder == remote), $"a replaced file's line names its folder: {string.Join(", ", replaceReports.Select(p => $"{p.Name}→'{p.ToFolder}'"))}");
                    }
                    Assert.AreEqual("new", RemoteRun($"cat '{remote}/up.txt'").Trim(), "the new bytes are on the server");
                    Assert.AreEqual("640", RemoteRun($"stat -c %a '{remote}/up.txt'").Trim(), "the server keeps the mode");

                    // A writable file in a folder the user cannot write: no part file can be made
                    // there, so the file is written in place, as before V6.
                    RemoteRun($"mkdir -p '{remote}/fixed' && printf old > '{remote}/fixed/up.txt' && chmod 664 '{remote}/fixed/up.txt' && chmod 555 '{remote}/fixed'");
                    CopyReport inFixed = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), $"{remote}/fixed", Overwrite: true)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, inFixed.Copied, $"a file in a folder you cannot write is replaced in place: {inFixed.Summary}");
                    Assert.AreEqual("new", RemoteRun($"cat '{remote}/fixed/up.txt'").Trim(), "the new bytes are in it");
                    Assert.AreEqual("664", RemoteRun($"stat -c %a '{remote}/fixed/up.txt'").Trim(), "and it keeps its mode");
                    Assert.AreEqual(string.Empty, RemoteRun($"ls -a '{remote}/fixed' | grep shh-part || true").Trim(), "no part file was made");
                    RemoteRun($"chmod 755 '{remote}/fixed'");

                    RemoteRun($"printf old > '{remote}/up.txt'");
                    var mine = new FileInfo(Path.Combine(target, "up.txt"));
                    File.WriteAllText(mine.FullName, "mine");
                    using WindowsIdentity me = WindowsIdentity.GetCurrent();
                    FileSecurity onlyMe = mine.GetAccessControl();
                    onlyMe.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    onlyMe.AddAccessRule(new FileSystemAccessRule(me.User!, FileSystemRights.FullControl, AccessControlType.Allow));
                    mine.SetAccessControl(onlyMe);
                    CopyReport here = await queue.Add(
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), target, Overwrite: true)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, here.Copied, here.Summary);
                    Assert.AreEqual("old", File.ReadAllText(Path.Combine(target, "up.txt")), "the new bytes are here");
                    FileSecurity kept = mine.GetAccessControl();
                    Assert.IsTrue(kept.AreAccessRulesProtected, "a private file stays private: nothing from its folder");
                    Assert.AreEqual(1, kept.GetAccessRules(true, true, typeof(SecurityIdentifier)).Count, "and only its own rule");

                    using (var locked = new FileStream(Path.Combine(local, "up.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        locked.Lock(0, long.MaxValue);
                        CopyReport incomplete = await queue.Add(
                            [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), remote, Overwrite: true)])
                            .WaitAsync(TimeSpan.FromSeconds(30));
                        Assert.AreEqual(1, incomplete.Failed.Count, incomplete.Summary);
                        Assert.IsFalse(incomplete.Failed[0].Reason.Contains("incomplete", StringComparison.Ordinal), "the real reason: the old file was never touched");
                        Assert.AreEqual("old", RemoteRun($"cat '{remote}/up.txt'").Trim(), "a failed replace leaves the old file whole");
                        Assert.AreEqual(string.Empty, RemoteRun($"ls -a '{remote}' | grep shh-part || true").Trim(), "no part file is left");
                    }

                    RemoteRun($"chmod 444 '{remote}/up.txt'");
                    string before = RemoteRun($"stat -c %s '{remote}/up.txt'").Trim();
                    CopyReport denied = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), remote, Overwrite: true)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, denied.Failed.Count, denied.Summary);
                    Assert.IsFalse(denied.Failed[0].Reason.Contains("incomplete", StringComparison.Ordinal), "the real reason, not incomplete");
                    Assert.AreEqual(before, RemoteRun($"stat -c %s '{remote}/up.txt'").Trim(), "the file is unchanged");

                    string askLocal = Path.Combine(_directory, "ask-local");
                    Directory.CreateDirectory(askLocal);
                    File.WriteAllText(Path.Combine(askLocal, "a.txt"), "A");
                    File.WriteAllText(Path.Combine(askLocal, "b.txt"), "B");
                    File.WriteAllText(Path.Combine(askLocal, "c.txt"), "C");
                    File.WriteAllText(Path.Combine(askLocal, "d.txt"), "D");
                    RemoteRun($"mkdir -p '{remote}/ask' && printf one > '{remote}/ask/a.txt' && printf two > '{remote}/ask/b.txt' && printf three > '{remote}/ask/c.txt'");
                    var answers = new Queue<ExistingAnswer>([ExistingAnswer.Skip, ExistingAnswer.OverwriteAll]);
                    var asked = new List<ExistingFile>();
                    queue.AskExisting = (existing, _) =>
                    {
                        asked.Add(existing);
                        return Task.FromResult(answers.Dequeue());
                    };
                    var askedProgress = new List<CopyProgress>();
                    void OnAskedProgress(CopyProgress progress)
                    {
                        lock (askedProgress)
                        {
                            askedProgress.Add(progress);
                        }
                    }

                    queue.Progressed += OnAskedProgress;
                    CopyReport askedReport = await queue.Add(
                        [
                            new CopyItem(CopyDirection.ToServer, askLocal, new FileEntry("a.txt", FileKind.File, 1, DateTime.UtcNow, false), $"{remote}/ask", Ask: true),
                            new CopyItem(CopyDirection.ToServer, askLocal, new FileEntry("b.txt", FileKind.File, 1, DateTime.UtcNow, false), $"{remote}/ask", Ask: true),
                            new CopyItem(CopyDirection.ToServer, askLocal, new FileEntry("c.txt", FileKind.File, 1, DateTime.UtcNow, false), $"{remote}/ask", Ask: true),
                        ]).WaitAsync(TimeSpan.FromSeconds(30));
                    queue.Progressed -= OnAskedProgress;
                    CopyProgress lastAsked;
                    lock (askedProgress)
                    {
                        lastAsked = askedProgress.Last();
                    }

                    Assert.AreEqual(3, lastAsked.FileCount, "three files in the batch");
                    Assert.AreEqual(3, lastAsked.FileNumber, "the last one is the third");
                    Assert.AreEqual(3L, lastAsked.BatchTotal, "their sizes");
                    Assert.AreEqual(2, asked.Count, "asked twice: Skip, then Overwrite All");
                    Assert.AreEqual("a.txt", asked[0].Name, "the first file asked about");
                    Assert.AreEqual($"{remote}/ask", asked[0].Folder, "its folder");
                    Assert.AreEqual("one", RemoteRun($"cat '{remote}/ask/a.txt'").Trim(), "the first file is unchanged");
                    Assert.AreEqual("B", RemoteRun($"cat '{remote}/ask/b.txt'").Trim(), "the second is replaced");
                    Assert.AreEqual("C", RemoteRun($"cat '{remote}/ask/c.txt'").Trim(), "the third is replaced without asking");
                    Assert.AreEqual(1, askedReport.Skipped.Count, askedReport.Summary);
                    Assert.AreEqual(2, askedReport.Copied, askedReport.Summary);

                    var never = new TaskCompletionSource<ExistingAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var asking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.AskExisting = (_, _) =>
                    {
                        asking.TrySetResult();
                        return never.Task;
                    };
                    Task<CopyReport> waiting = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, askLocal, new FileEntry("a.txt", FileKind.File, 1, DateTime.UtcNow, false), $"{remote}/ask", Ask: true)]);
                    await asking.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    queue.Stop();
                    CopyReport stoppedAsk = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.IsTrue(stoppedAsk.Stopped, stoppedAsk.Summary);
                    queue.AskExisting = null;
                    CopyReport after = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, askLocal, new FileEntry("d.txt", FileKind.File, 1, DateTime.UtcNow, false), $"{remote}/ask")])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, after.Copied, after.Summary);
                }
            }
        }
        finally
        {
            RemoteRun($"chmod -R u+w '{remote}' 2>/dev/null; rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_server_copies_to_itself()
    {
        RequireFixture();
        string root = $"/tmp/shh-files-{Guid.NewGuid():N}";
        string a = $"{root}/a";
        try
        {
            RemoteRun($"mkdir -p '{a}/pack/sub' '{root}/stop' && " +
                $"printf '#!/bin/sh\\n' > '{a}/pack/run.sh' && chmod 755 '{a}/pack/run.sh' && " +
                $"printf 'top secret' > '{a}/pack/secret.txt' && chmod 600 '{a}/pack/secret.txt' && " +
                $"printf 'inner' > '{a}/pack/sub/inner.txt' && " +
                $"head -c 20000000 /dev/urandom > '{a}/pack/big.bin' && " +
                $"ln -s run.sh '{a}/pack/link' && " +
                $"find '{a}/pack' -type f -exec touch -d '2026-01-02 03:04:05 UTC' {{}} +");
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    foreach ((bool onServer, string tag) in new[] { (true, "server"), (false, "pc") })
                    {
                        string target = $"{root}/b-{tag}";
                        string there = $"{root}/there-{tag}";
                        string links = $"{root}/links-{tag}";
                        RemoteRun($"mkdir -p '{target}'");
                        string before = Hashes($"{a}/pack");
                        var queue = new CopyQueue(new LocalFiles(), files) { CopyOnServer = onServer };
                        var routes = new HashSet<string>();
                        queue.Progressed += p =>
                        {
                            if (p.Route is not null)
                            {
                                lock (routes)
                                {
                                    routes.Add(p.Route);
                                }
                            }
                        };

                        CopyReport copied = await RunCopyAsync(
                            queue,
                            [Item("pack", FileKind.Folder, 0, a, target)],
                            TimeSpan.FromSeconds(60));
                        Assert.AreEqual("4 copied · 1 skipped (a link)", copied.Summary, copied.Summary);
                        Assert.AreEqual(before, Hashes($"{target}/pack"), "the bytes");
                        Assert.AreEqual("755 600", Modes($"{target}/pack/run.sh", $"{target}/pack/secret.txt"), "the permissions");
                        Assert.AreEqual("1767323045", RemoteRun($"stat -c %Y '{target}/pack/run.sh'").Trim(), "the changed time");
                        Assert.AreEqual(string.Empty, RemoteRun($"find '{target}' -name '*.shh-part'").Trim(), "no part is left");
                        Assert.IsTrue(routes.SetEquals([onServer ? "on the server" : "through this PC"]), string.Join(",", routes));

                        RemoteRun($"mkdir -p '{there}' '{links}' && printf old > '{there}/run.sh' && chmod 640 '{there}/run.sh' && ln -s ../a/pack/run.sh '{links}/run.sh'");
                        CopyReport replaced = await RunCopyAsync(
                            queue,
                            [Item("run.sh", FileKind.File, 0, $"{a}/pack", there, overwrite: true)],
                            TimeSpan.FromSeconds(60));
                        Assert.AreEqual("1 copied", replaced.Summary, replaced.Summary);
                        Assert.AreEqual("640", Modes($"{there}/run.sh"), "a replaced file keeps its permissions");

                        CopyReport same = await RunCopyAsync(
                            queue,
                            [Item("run.sh", FileKind.File, 0, $"{a}/pack", links, overwrite: true)],
                            TimeSpan.FromSeconds(60));
                        Assert.AreEqual("1 skipped (the same file)", same.Summary, same.Summary);
                        Assert.AreEqual(before, Hashes($"{a}/pack"), "the source is whole");
                    }

                    string stop = $"{root}/stop";
                    RemoteRun($"printf old > '{stop}/big.bin'");
                    await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
                    string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
                    (Session stopSession, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
                    await using (stopSession)
                    {
                        RemoteFiles stopFiles = stopSession.OpenFiles(out string? stopRefusal) ?? throw new AssertFailedException(stopRefusal ?? "no files");
                        await using (stopFiles)
                        {
                            var queue = new CopyQueue(new LocalFiles(), stopFiles) { CopyOnServer = false };
                            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            queue.Progressed += _ => started.TrySetResult();
                            Task<CopyReport> running = queue.Add(
                                [Item("big.bin", FileKind.File, 20_000_000, $"{a}/pack", stop, overwrite: true)]);
                            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                            queue.Stop();
                            CopyReport stopped = await running.WaitAsync(TimeSpan.FromSeconds(60));
                            Assert.IsTrue(stopped.Stopped, stopped.Summary);
                            Assert.AreEqual("old", RemoteRun($"cat '{stop}/big.bin'").Trim(), "the old file is whole");
                            Assert.AreEqual(string.Empty, RemoteRun($"find '{stop}' -name '*.shh-part'").Trim(), "no part is left");
                        }
                    }
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{root}'");
        }
    }

    [TestMethod]
    public async Task A_server_moves_within_itself()
    {
        RequireFixture();
        string root = $"/tmp/shh-files-{Guid.NewGuid():N}";
        string shm = $"/dev/shm/shh-files-{Guid.NewGuid():N}";
        string a = $"{root}/a";
        string b = $"{root}/b";
        string alias = $"{root}/alias";
        try
        {
            RemoteRun($"mkdir -p '{a}/pack' '{a}/more' '{b}/more' '{a}/deep/sub' '{a}/other/sub' '{shm}' && " +
                $"printf move > '{a}/pack/move.txt' && chmod 600 '{a}/pack/move.txt' && ln -s move.txt '{a}/pack/link' && " +
                $"printf new > '{a}/more/new.txt' && printf theirs > '{a}/more/already.txt' && printf mine > '{b}/more/already.txt' && " +
                $"printf far > '{a}/other/sub/far.txt' && ln -s a '{alias}'");
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);

                    string inode = RemoteRun($"stat -c %i '{a}/pack/move.txt'").Trim();
                    CopyReport moved = await RunCopyAsync(
                        queue,
                        [Item("pack", FileKind.Folder, 0, a, b, work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 folder moved", moved.Summary, moved.Summary);
                    Assert.AreEqual(inode, RemoteRun($"stat -c %i '{b}/pack/move.txt'").Trim(), "renamed, not copied");
                    Assert.AreEqual("move.txt", RemoteRun($"readlink '{b}/pack/link'").Trim(), "a link moves as a link");

                    CopyReport into = await RunCopyAsync(
                        queue,
                        [Item("more", FileKind.Folder, 0, a, b, work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 moved · 1 skipped (already there)", into.Summary, into.Summary);
                    Assert.AreEqual("theirs", RemoteRun($"cat '{a}/more/already.txt'").Trim(), "the skipped one stays");

                    CopyReport itself = await RunCopyAsync(
                        queue,
                        [Item("deep", FileKind.Folder, 0, a, $"{a}/deep/sub", work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("into itself", itself.Skipped.Single().Reason);

                    CopyReport sameFolder = await RunCopyAsync(
                        queue,
                        [Item("deep", FileKind.Folder, 0, a, alias, work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("the same folder", sameFolder.Skipped.Single().Reason);
                    Assert.AreEqual("here", RemoteRun($"test -d '{a}/deep/sub' && echo here || echo gone").Trim(), "nothing moved");

                    CopyReport far = await RunCopyAsync(
                        queue,
                        [Item("other", FileKind.Folder, 0, a, shm, work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 moved", far.Summary, far.Summary);
                    Assert.AreEqual("far", RemoteRun($"cat '{shm}/other/sub/far.txt'").Trim(), "the bytes arrived");
                    Assert.AreEqual("gone", RemoteRun($"test -e '{a}/other' && echo here || echo gone").Trim(), "the original left");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{root}' '{shm}'");
        }
    }

    [TestMethod]
    public async Task Moving_and_deleting()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        string target = Path.Combine(_directory, "move-here");
        Directory.CreateDirectory(Path.Combine(target, "pack"));
        File.WriteAllText(Path.Combine(target, "pack", "already.txt"), "mine");
        string localPack = Path.Combine(_directory, "pack2");
        Directory.CreateDirectory(Path.Combine(localPack, "sub"));
        File.WriteAllText(Path.Combine(localPack, "sub", "inner.txt"), "inner");
        string kept = Path.Combine(_directory, "junction-kept");
        Directory.CreateDirectory(kept);
        File.WriteAllText(Path.Combine(kept, "keep.txt"), "keep");
        string junction = Path.Combine(_directory, "junction");
        string dot = Path.Combine(_directory, "foo.");
        File.WriteAllText(Path.Combine(_directory, "foo"), "foo");
        File.WriteAllText(Path.Combine(_directory, "bar"), "bar");
        File.WriteAllText(Path.Combine(_directory, "baz"), "baz");
        File.WriteAllText(@"\\?\" + dot, "dot");
        RemoteRun($"mkdir -p '{remote}/pack' '{remote}/to-server' '{remote}/link-pack/kept' '{remote}/link-pack/pack' && " +
            $"printf moved > '{remote}/pack/move.txt' && printf theirs > '{remote}/pack/already.txt' && " +
            $"printf keep > '{remote}/link-pack/kept/keep.txt' && ln -s ../kept '{remote}/link-pack/pack/link' && printf data > '{remote}/link-pack/pack/data.txt'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);

                    CopyReport moved = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("pack", FileKind.Folder, 0, DateTime.UtcNow, false), target, Work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 moved · 1 skipped (already there)", moved.Summary, moved.Summary);
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/pack/move.txt' && echo here || echo gone").Trim(), "the moved file left the server");
                    Assert.AreEqual("theirs", RemoteRun($"cat '{remote}/pack/already.txt'").Trim(), "the skipped one stays");
                    Assert.AreEqual("here", RemoteRun($"test -d '{remote}/pack' && echo here || echo gone").Trim(), "the folder stays");
                    Assert.AreEqual("moved", File.ReadAllText(Path.Combine(target, "pack", "move.txt")), "the bytes are here");
                    Assert.AreEqual("mine", File.ReadAllText(Path.Combine(target, "pack", "already.txt")), "the local one is untouched");

                    CopyReport there = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("pack2", FileKind.Folder, 0, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 moved", there.Summary, there.Summary);
                    Assert.IsFalse(Directory.Exists(localPack), "nothing is left here");
                    Assert.AreEqual("inner", RemoteRun($"cat '{remote}/to-server/pack2/sub/inner.txt'").Trim(), "the bytes are there");

                    await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
                    RemoteRun($"mkdir -p '{remote}/grow' && head -c 4000000 /dev/zero > '{remote}/grow/grow.bin'");
                    string growTarget = Path.Combine(_directory, "grow-target");
                    Directory.CreateDirectory(growTarget);
                    string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
                    (Session growSession, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
                    await using (growSession)
                    {
                        RemoteFiles growFiles = growSession.OpenFiles(out string? growRefusal) ?? throw new AssertFailedException(growRefusal ?? "no files");
                        await using (growFiles)
                        {
                            var growQueue = new CopyQueue(new LocalFiles(), growFiles);
                            var progressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            growQueue.Progressed += _ => progressed.TrySetResult();
                            Task<CopyReport> growing = growQueue.Add(
                                [new CopyItem(CopyDirection.ToHere, $"{remote}/grow", new FileEntry("grow.bin", FileKind.File, 4000000, DateTime.UtcNow, false), growTarget, Work: FileWork.Move)]);
                            await progressed.Task.WaitAsync(TimeSpan.FromSeconds(30));
                            RemoteRun($"printf '\\nnew line' >> '{remote}/grow/grow.bin'");
                            CopyReport changed = await growing.WaitAsync(TimeSpan.FromSeconds(60));
                            Assert.AreEqual(1, changed.Failed.Count, changed.Summary);
                            Assert.AreEqual(1, changed.Copied, "the kept original counts as copied");
                            Assert.AreEqual(0, changed.Moved, "nothing was moved");
                            StringAssert.Contains(changed.Failed[0].Reason, "copied, but it changed meanwhile: the original is kept");
                            StringAssert.Contains(RemoteRun($"cat '{remote}/grow/grow.bin'"), "new line", "the original stays with the new line");
                            Assert.IsTrue(File.Exists(Path.Combine(growTarget, "grow.bin")), "the copy is here");
                        }
                    }

                    CopyReport linkMoved = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, $"{remote}/link-pack/pack", new FileEntry("link", FileKind.Folder, 0, DateTime.UtcNow, false), target, Work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 skipped (a link)", linkMoved.Summary, linkMoved.Summary);
                    Assert.IsFalse(File.Exists(Path.Combine(target, "link")), "nothing was copied");
                    Assert.AreEqual("keep", RemoteRun($"cat '{remote}/link-pack/kept/keep.txt'").Trim(), "the link's target stays");
                    Assert.AreEqual("here", RemoteRun($"test -L '{remote}/link-pack/pack/link' && echo here || echo gone").Trim(), "the link stays");

                    CopyReport linkGone = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, $"{remote}/link-pack/pack", new FileEntry("link", FileKind.Folder, 0, DateTime.UtcNow, false), string.Empty, Work: FileWork.Delete)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 deleted", linkGone.Summary, linkGone.Summary);
                    Assert.AreEqual("gone", RemoteRun($"test -L '{remote}/link-pack/pack/link' && echo here || echo gone").Trim(), "the link is gone");
                    Assert.AreEqual("keep", RemoteRun($"cat '{remote}/link-pack/kept/keep.txt'").Trim(), "the link's target stays");

                    CopyReport linkDeleted = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToHere, $"{remote}/link-pack", new FileEntry("pack", FileKind.Folder, 0, DateTime.UtcNow, false), string.Empty, Work: FileWork.Delete)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 deleted", linkDeleted.Summary, linkDeleted.Summary);
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/link-pack/pack' && echo here || echo gone").Trim(), "the folder is gone");
                    Assert.AreEqual("keep", RemoteRun($"cat '{remote}/link-pack/kept/keep.txt'").Trim(), "the link's target stays");

                    // Marked files go six at a time: only those, a refused one stops none, and what stays is named in their order.
                    RemoteRun($"mkdir -p '{remote}/marked/dir' '{remote}/locked' && cd '{remote}' && touch marked/{{1,2,3,4,5,6,7,8}}.txt marked/not-marked.txt marked/dir/in.txt locked/no.txt && chmod 555 locked");
                    CopyItem Marked(string folder, string name, FileKind kind = FileKind.File) =>
                        new(CopyDirection.ToHere, $"{remote}/{folder}", new FileEntry(name, kind, 0, DateTime.UtcNow, false), string.Empty, Work: FileWork.Delete);
                    CopyReport marked = await RunCopyAsync(
                        queue,
                        [Marked("marked", "1.txt"), Marked("marked", "not-there.txt"), Marked("locked", "no.txt"), .. Enumerable.Range(2, 6).Select(i => Marked("marked", $"{i}.txt")), Marked("marked", "dir", FileKind.Folder), Marked("marked", "8.txt")],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual((9, "not-there.txt no.txt"), (marked.Deleted, string.Join(' ', marked.Failed.Select(problem => problem.Name))), marked.Summary);
                    Assert.AreEqual("locked/no.txt marked/not-marked.txt", RemoteRun($"cd '{remote}' && find marked locked -type f | sort; chmod 755 locked").Trim().ReplaceLineEndings(" "), "nothing else went");

                    LocalFilesTests.MakeJunction(junction, kept);
                    CopyReport junctionMoved = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("junction", FileKind.Folder, 0, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Move)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 skipped (a link)", junctionMoved.Summary, junctionMoved.Summary);
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/to-server/junction' && echo here || echo gone").Trim(), "nothing was copied");
                    Assert.AreEqual("keep", File.ReadAllText(Path.Combine(kept, "keep.txt")), "the junction's target stays");
                    Assert.IsTrue(Directory.Exists(junction), "the junction stays");

                    CopyReport junctionDeleted = await RunCopyAsync(
                        queue,
                        [new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("junction", FileKind.Link, 0, DateTime.UtcNow, false), string.Empty, Work: FileWork.Delete)],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual("1 deleted", junctionDeleted.Summary, junctionDeleted.Summary);
                    Assert.IsFalse(Directory.Exists(junction), "the junction is gone");
                    Assert.AreEqual("keep", File.ReadAllText(Path.Combine(kept, "keep.txt")), "the kept folder stays");

                    // Synchronising makes the server like this PC (PLAN.md 7.1): what changed there
                    // since the list was made is neither replaced nor deleted.
                    async Task<SyncList> ReadAsync(string folder)
                    {
                        SyncList list = await FolderSync.ReadAsync(
                            new SyncSide(Local: true, Path.Combine(_directory, folder), "this PC"),
                            new SyncSide(Local: false, $"{remote}/{folder}", "the server"),
                            inside: true, files, new Progress<int>(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(60));
                        list.Follow(SyncWay.RightLikeLeft);
                        return list;
                    }

                    Directory.CreateDirectory(Path.Combine(_directory, "copies"));
                    Directory.CreateDirectory(Path.Combine(_directory, "deletes"));
                    File.WriteAllText(Path.Combine(_directory, "copies", "a.txt"), "mine");
                    File.WriteAllText(Path.Combine(_directory, "copies", "new.txt"), "mine");
                    RemoteRun($"mkdir -p '{remote}/copies' '{remote}/deletes/old/deep' && cd '{remote}' && printf theirs > copies/a.txt && printf old > deletes/file.txt && printf old > deletes/old/deep/file.txt");
                    SyncList copies = await ReadAsync("copies");
                    SyncList deletes = await ReadAsync("deletes");
                    Assert.AreEqual((2, 2), (copies.Count().Copies, deletes.Count().Deletes), "two to copy, two to delete");
                    RemoteRun($"cd '{remote}' && printf changed > copies/a.txt && printf came > copies/new.txt && printf changed > deletes/file.txt && printf came > deletes/old/deep/new.txt");
                    CopyReport notCopied = await RunCopyAsync(queue, copies.Items(), TimeSpan.FromSeconds(60));
                    CopyReport notDeleted = await RunCopyAsync(queue, deletes.Items(), TimeSpan.FromSeconds(60));
                    Assert.AreEqual(
                        "changed came changed old came",
                        RemoteRun($"cd '{remote}'; for f in copies/a.txt copies/new.txt deletes/file.txt deletes/old/deep/file.txt deletes/old/deep/new.txt; do cat $f 2>/dev/null || printf gone; echo; done").Trim().ReplaceLineEndings(" "),
                        "nothing on the server was replaced or deleted");
                    Assert.AreEqual((2, 2), (notCopied.Failed.Count, notDeleted.Failed.Count), $"each one is said: {notCopied.Summary} / {notDeleted.Summary}");

                    // Plain files in the same delete batch go to the Recycle Bin in one
                    // chunk; the names the per-item path refuses must not ride along
                    // (the shell would take foo. for the unselected foo) (vetting R3-1).
                    CopyReport dotFiles = await RunCopyAsync(
                        queue,
                        [
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("bar", FileKind.File, 3, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Delete),
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("foo.", FileKind.File, 0, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Delete),
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("foo.", FileKind.Link, 0, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Delete),
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("foo.", FileKind.File, 0, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Move),
                            new CopyItem(CopyDirection.ToServer, _directory, new FileEntry("baz", FileKind.File, 3, DateTime.UtcNow, false), $"{remote}/to-server", Work: FileWork.Delete),
                        ],
                        TimeSpan.FromSeconds(60));
                    Assert.AreEqual(3, dotFiles.Skipped.Count, dotFiles.Summary);
                    Assert.IsTrue(dotFiles.Skipped.All(skip => skip.Name == "foo."), dotFiles.Summary);
                    Assert.AreEqual(2, dotFiles.Deleted, "only bar and baz are deleted: " + dotFiles.Summary);
                    Assert.AreEqual(0, dotFiles.Moved, "nothing moved");
                    Assert.IsFalse(File.Exists(Path.Combine(_directory, "bar")) || File.Exists(Path.Combine(_directory, "baz")), "bar and baz are gone");
                    Assert.IsTrue(File.Exists(Path.Combine(_directory, "foo")), "the unselected file foo stays");
                    Assert.AreEqual("foo", File.ReadAllText(Path.Combine(_directory, "foo")), "the file foo stays");
                    Assert.AreEqual("dot", File.ReadAllText(@"\\?\" + dot), "the file foo. stays");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
            foreach (string name in new[] { "bar", "baz" })
            {
                string deleted = Path.Combine(_directory, name);
                if (!File.Exists(deleted))
                {
                    LocalFilesTests.DeleteRecycled(await LocalFilesTests.FindRecycledAsync(deleted));
                }
            }

            if (File.Exists(@"\\?\" + dot))
            {
                File.Delete(@"\\?\" + dot);
            }
        }
    }

    [TestMethod]
    public async Task Closing_a_queue_cleans_up()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "local");
        Directory.CreateDirectory(local);
        File.WriteAllBytes(Path.Combine(local, "big.bin"), new byte[20000000]);
        File.WriteAllText(Path.Combine(local, "late.txt"), "late");
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    queue.Progressed += _ => started.TrySetResult();
                    _ = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("big.bin", FileKind.File, 20000000, DateTime.UtcNow, false), remote)]);
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
                    var watch = Stopwatch.StartNew();
                    Task closing = queue.CloseAsync();
                    Task<CopyReport> late = queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("late.txt", FileKind.File, 4, DateTime.UtcNow, false), remote)]);
                    await closing.WaitAsync(TimeSpan.FromSeconds(6));
                    Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(6), $"the close took {watch.Elapsed.TotalSeconds:0.0} s");
                    CopyReport refused = await late.WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.IsTrue(refused is { Stopped: true, NeverBegan: true, Copied: 0 }, $"a closing queue takes no more work: {refused.Summary}");
                    Assert.AreEqual(string.Empty, RemoteRun($"ls -A '{remote}'").Trim(), "the server folder is empty");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task An_edit_goes_on_on_its_callers_thread()
    {
        RequireFixture();
        (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
        await using (session)
        {
            RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
            await using (files)
            {
                // No RunContinuationsAsynchronously: a continuation that does not ask for
                // its context runs on the pool thread that completes this.
                var current = new TaskCompletionSource<(RemoteFiles Files, CopyQueue Queue)>();
                int callerThread = 0, statusThread = 0;
                using var edits = new ServerEdits(() => current.Task, "fixture") { Status = (_, _) => statusThread = Environment.CurrentManagedThreadId };
                var thread = new Thread(() =>
                {
                    callerThread = Environment.CurrentManagedThreadId;
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                    _ = dispatcher.InvokeAsync(async () =>
                    {
                        try
                        {
                            Task open = edits.OpenAsync("/tmp", new FileEntry("tmp", FileKind.Folder, 0, DateTime.UtcNow, false));
                            _ = Task.Run(() => current.SetResult((files, null!)));
                            await open;
                        }
                        finally
                        {
                            dispatcher.InvokeShutdown();
                        }
                    });
                    Dispatcher.Run();
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(10)), "the dispatcher thread ended");
                Assert.AreEqual(callerThread, statusThread, "after the files are fetched, OpenAsync goes on on its caller's thread");
            }
        }
    }

    [TestMethod]
    public async Task Commands_list_and_move()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/sub' && printf hello > '{remote}/one.txt' && printf log > '{remote}/a.log' && printf x > '{remote}/.hidden' && printf in > '{remote}/sub/inner.txt' && ln -s sub '{remote}/linkdir' && mkdir -p '{remote}/closed/in' && printf x > '{remote}/closed/in/x.txt' && chmod 111 '{remote}/closed'");
        string local = Path.Combine(_directory, "here");
        Directory.CreateDirectory(Path.Combine(local, "sub"));
        File.WriteAllText(Path.Combine(local, "down.txt"), "down");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = local, ServerFolder = remote };
                    var commands = new FileCommands(desk);

                    await commands.RunAsync("ls", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "one.txt");
                    StringAssert.Contains(desk.Printed, "sub/");
                    Assert.IsFalse(desk.Printed.Contains(".hidden", StringComparison.Ordinal), "a hidden name needs -a");

                    desk.Reset();
                    await commands.RunAsync("ls -a", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, ".hidden");

                    desk.Reset();
                    await commands.RunAsync("ls -l", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "one.txt");
                    StringAssert.Contains(desk.Printed, "rw");

                    desk.Reset();
                    await commands.RunAsync("ls *.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "one.txt");
                    Assert.IsFalse(desk.Printed.Contains("a.log", StringComparison.Ordinal), "only the .txt");

                    desk.Reset();
                    await commands.RunAsync("ls -la", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, ".hidden");
                    StringAssert.Contains(desk.Printed, "rw");

                    desk.Reset();
                    await commands.RunAsync("ls -l *.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "one.txt");
                    StringAssert.Contains(desk.Printed, "rw");

                    desk.Reset();
                    await commands.RunAsync("ls -x", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "ls: -x is not an option");
                    Assert.IsFalse(desk.Printed.Contains("one.txt", StringComparison.Ordinal), "nothing is listed");

                    desk.Reset();
                    await commands.RunAsync("ls", 80, CancellationToken.None);
                    int folderAt = desk.Printed.IndexOf("sub/", StringComparison.Ordinal);
                    int logAt = desk.Printed.IndexOf("a.log", StringComparison.Ordinal);
                    int oneAt = desk.Printed.IndexOf("one.txt", StringComparison.Ordinal);
                    Assert.IsTrue(folderAt >= 0 && folderAt < logAt && logAt < oneAt, $"folders first, then names: {desk.Printed}");

                    desk.Reset();
                    await commands.RunAsync("ls linkdir", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "inner.txt");

                    desk.Reset();
                    await commands.RunAsync("ls closed/in", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "x.txt");

                    await commands.RunAsync("cd sub", 80, CancellationToken.None);
                    Assert.AreEqual($"{remote}/sub", desk.ServerFolder);
                    desk.Reset();
                    await commands.RunAsync("pwd", 80, CancellationToken.None);
                    Assert.AreEqual($"{remote}/sub", desk.Printed.Trim());

                    await commands.RunAsync("cd", 80, CancellationToken.None);
                    Assert.AreEqual(files.Home, desk.ServerFolder, "no folder is the home folder");

                    await commands.RunAsync("lcd sub", 80, CancellationToken.None);
                    Assert.AreEqual(Path.Combine(local, "sub"), desk.HereFolder);
                    await commands.RunAsync("lcd " + local, 80, CancellationToken.None);
                    desk.Reset();
                    await commands.RunAsync("lls", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "down.txt");

                    desk.Reset();
                    await commands.RunAsync("nope", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "no such command");
                }
            }
        }
        finally
        {
            RemoteRun($"chmod 755 '{remote}/closed'; rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Names_cannot_move_the_cursor()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}' && touch '{remote}/a'$'\\x1b'\"[2Jb\"");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);
                    await commands.RunAsync("ls", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "a\\x1B[2Jb");
                    Assert.IsFalse(desk.Printed.Contains('\u001b'), "the escape is shown, never obeyed");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Get_and_put()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/sub' && printf hello > '{remote}/one.txt' && printf log > '{remote}/a.log' && printf log > '{remote}/b.log' && printf in > '{remote}/sub/inner.txt' && ln -s sub '{remote}/current'");
        string local = Path.Combine(_directory, "here");
        Directory.CreateDirectory(Path.Combine(local, "sub"));
        File.WriteAllText(Path.Combine(local, "down.txt"), "down");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = local, ServerFolder = remote };
                    var commands = new FileCommands(desk);

                    await commands.RunAsync("get one.txt", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("get one.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("hello", File.ReadAllText(Path.Combine(local, "one.txt")));

                    desk.Reset();
                    await commands.RunAsync("get one.txt renamed.txt", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("get one.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("hello", File.ReadAllText(Path.Combine(local, "renamed.txt")));

                    desk.Reset();
                    await commands.RunAsync($"get one.txt '{Path.Combine(local, "sub")}'", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("hello", File.ReadAllText(Path.Combine(local, "sub", "one.txt")));

                    RemoteRun($"printf new > '{remote}/one.txt'");
                    desk.Reset();
                    await commands.RunAsync("get one.txt", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("get one.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("new", File.ReadAllText(Path.Combine(local, "one.txt")), "a typed get overwrites");

                    desk.Reset();
                    await commands.RunAsync("get sub", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "sub: a folder, use -r");
                    desk.Reset();
                    await commands.RunAsync("get -r sub", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("get sub: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("in", File.ReadAllText(Path.Combine(local, "sub", "inner.txt")));

                    desk.Reset();
                    await commands.RunAsync("mget *.log", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("mget *.log: 2 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("log", File.ReadAllText(Path.Combine(local, "a.log")));
                    Assert.AreEqual("log", File.ReadAllText(Path.Combine(local, "b.log")));

                    desk.Reset();
                    await commands.RunAsync("mget *.none", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "*.none: nothing matches");

                    desk.Reset();
                    await commands.RunAsync("put down.txt", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put down.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("down", RemoteRun($"cat '{remote}/down.txt'").Trim());

                    desk.Reset();
                    await commands.RunAsync("put down.txt up.txt", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put down.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("down", RemoteRun($"cat '{remote}/up.txt'").Trim());

                    desk.Reset();
                    await commands.RunAsync("put sub", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "sub: a folder, use -r");
                    desk.Reset();
                    await commands.RunAsync("put -r sub", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put sub: 2 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("in", RemoteRun($"cat '{remote}/sub/inner.txt'").Trim());

                    desk.Reset();
                    await commands.RunAsync("get *.log", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("get *.log: 2 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("log", File.ReadAllText(Path.Combine(local, "a.log")));
                    Assert.AreEqual("log", File.ReadAllText(Path.Combine(local, "b.log")));

                    desk.Reset();
                    await commands.RunAsync("get *.log one.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "one.txt: not a folder");

                    desk.Reset();
                    await commands.RunAsync("put DOWN.TXT", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put DOWN.TXT: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("down", RemoteRun($"cat '{remote}/down.txt'").Trim());

                    desk.Reset();
                    await commands.RunAsync($"put down.txt '{remote}/sub/'", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put down.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("down", RemoteRun($"cat '{remote}/sub/down.txt'").Trim());

                    desk.Reset();
                    await commands.RunAsync("put down.txt current/", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put down.txt: 1 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("down", RemoteRun($"cat '{remote}/sub/down.txt'").Trim(), "the link's folder");

                    File.WriteAllText(Path.Combine(local, "a.log"), "a");
                    File.WriteAllText(Path.Combine(local, "b.log"), "b");
                    desk.Reset();
                    await commands.RunAsync("put *.log", 80, CancellationToken.None);
                    await desk.WaitAsync(text => text.Contains("put *.log: 2 copied", StringComparison.Ordinal), TimeSpan.FromSeconds(30));
                    Assert.AreEqual("a", RemoteRun($"cat '{remote}/a.log'").Trim());
                    Assert.AreEqual("b", RemoteRun($"cat '{remote}/b.log'").Trim());

                    string before = RemoteRun($"cat '{remote}/one.txt'").Trim();
                    desk.Reset();
                    await commands.RunAsync("put *.log one.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "one.txt: not a folder");
                    Assert.AreEqual(before, RemoteRun($"cat '{remote}/one.txt'").Trim(), "one.txt is unchanged");

                    desk.HereFolder = string.Empty;
                    desk.Reset();
                    await commands.RunAsync("get one.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "the drives cannot take a copy");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_server_name_never_breaks_a_console_line()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p \"{remote}/bad\"$'\\n'\"name\"");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);
                    await commands.RunAsync("get bad*", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "bad\\x0Aname: a folder, use -r", "the name is shown, its newline escaped");
                    Assert.IsFalse(desk.Printed.Split('\n').Contains("name: a folder, use -r"), "a newline in a name never starts a line of its own");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_path_keeps_its_root()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/~' '{remote}/~$plan' && printf root > '{remote}/shh-root-1.txt'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);

                    await commands.RunAsync("rm /shh-root-*", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "/shh-root-*: nothing matches");
                    Assert.AreEqual("root", RemoteRun($"cat '{remote}/shh-root-1.txt'").Trim(), "the file in the folder is still there");

                    // A folder really named ~: with the / after it, home would be meant.
                    Assert.AreEqual("./~", (await commands.CompleteAsync("rm -r ~", 7))?.Text);

                    desk.Reset();
                    await commands.RunAsync("ls /et*", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "etc/");

                    desk.Reset();
                    await commands.RunAsync("lls C:\\Win*", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "Windows\\");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Rm_never_follows_a_link()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/keep' '{remote}/gone/sub' '{remote}/dir' '{remote}/logs' && printf k > '{remote}/keep/file.txt' && printf f > '{remote}/file.txt' && ln -s ../keep '{remote}/gone/link' && printf i > '{remote}/gone/sub/inner.txt' && ln -s ../keep '{remote}/dir/link' && printf d > '{remote}/dir/data.txt' && ln -s file.txt '{remote}/link-to-file'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);

                    await commands.RunAsync("rm -r gone", 80, CancellationToken.None);
                    Assert.AreEqual("k", RemoteRun($"cat '{remote}/keep/file.txt'").Trim(), "the link's target is untouched");
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/gone' && echo here || echo gone").Trim());

                    await commands.RunAsync("rm link-to-file", 80, CancellationToken.None);
                    Assert.AreEqual("f", RemoteRun($"cat '{remote}/file.txt'").Trim(), "the file the link pointed to stays");
                    Assert.AreEqual("gone", RemoteRun($"test -L '{remote}/link-to-file' && echo here || echo gone").Trim());

                    await commands.RunAsync("rm -r dir", 80, CancellationToken.None);
                    Assert.AreEqual("k", RemoteRun($"cat '{remote}/keep/file.txt'").Trim(), "a link at depth is not followed either");
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/dir' && echo here || echo gone").Trim());

                    await commands.RunAsync(@"rm -r old\ logs", 80, CancellationToken.None);
                    Assert.AreEqual("here", RemoteRun($"test -d '{remote}/logs' && echo here || echo gone").Trim(), "a refused line deletes nothing");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Rm_refuses_the_folder_you_are_in()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/x/y' && printf k > '{remote}/x/keep.txt'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = $"{remote}/x/y" };
                    var commands = new FileCommands(desk);
                    foreach (string line in new[] { "rm -r .", "rm -r ..", "rm -r ../y", "rm -r " + remote + "/x", "rm -r ../../*" })
                    {
                        desk.Reset();
                        await commands.RunAsync(line, 80, CancellationToken.None);
                        StringAssert.Contains(desk.Printed, "you are in it");
                    }

                    Assert.AreEqual("yes", RemoteRun($"test -d '{remote}/x/y' && echo yes").Trim(), "the folder is still there");
                    Assert.AreEqual("k", RemoteRun($"cat '{remote}/x/keep.txt'").Trim(), "and what it holds");

                    RemoteRun($"ln -s x '{remote}/up'");
                    desk.ServerFolder = $"{remote}/x/y";
                    desk.Reset();
                    await commands.RunAsync($"rm {remote}/up", 80, CancellationToken.None);
                    Assert.AreEqual("gone", RemoteRun($"test -L '{remote}/up' && echo link || echo gone").Trim(), "the link is deleted");
                    Assert.AreEqual("k", RemoteRun($"cat '{remote}/x/keep.txt'").Trim(), "its target is not");

                    RemoteRun($"ln -s x '{remote}/up'");
                    desk.ServerFolder = $"{remote}/up";
                    desk.Reset();
                    await commands.RunAsync($"rm {remote}/up", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "you are in it");
                    Assert.AreEqual("link", RemoteRun($"test -L '{remote}/up' && echo link || echo gone").Trim(), "the link stays");

                    RemoteRun($"mkdir -p '{remote}/real' && printf k > '{remote}/real/keep.txt' && ln -s real '{remote}/via'");
                    desk.ServerFolder = $"{remote}/via";
                    desk.Reset();
                    await commands.RunAsync($"rm -r {remote}/real", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "you are in it");
                    Assert.AreEqual("k", RemoteRun($"cat '{remote}/real/keep.txt'").Trim(), "the folder you are in through a link is safe");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Rm_goes_on_after_a_failure()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/locked' && printf a > '{remote}/a.txt' && printf z > '{remote}/z.txt' && printf i > '{remote}/locked/inner.txt' && chmod 555 '{remote}/locked'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);
                    await commands.RunAsync("rm -r a.txt locked z.txt", 80, CancellationToken.None);
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/a.txt' && echo here || echo gone").Trim(), "the first file");
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/z.txt' && echo here || echo gone").Trim(), "the file after the failure");
                    Assert.AreEqual("i", RemoteRun($"cat '{remote}/locked/inner.txt'").Trim(), "the locked file stays");
                    StringAssert.Contains(desk.Printed, "inner.txt:");
                    Assert.IsTrue(desk.ChangedCount >= 1, "the pane was read again");
                }
            }
        }
        finally
        {
            RemoteRun($"chmod 755 '{remote}/locked'; rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_lost_connection_is_said_once()
    {
        RequireFixture();
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/pack' && for i in $(seq 1 5000); do printf x > \"{remote}/pack/f$i\"; done");
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);
                    long sentBefore = relay.ToUpstream;
                    Task run = commands.RunAsync("rm -r pack", 80, CancellationToken.None);
                    // The drop waits for the removes the app itself has sent
                    // (round 4's vet, V34-8).
                    await RemovesSentAsync(relay, sentBefore, run, desk);
                    relay.Drop();

                    await run.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual("connection lost", desk.Printed.Trim(), "one line for the command");

                    desk.Reset();
                    await commands.RunAsync("ls", 80, CancellationToken.None);
                    Assert.AreEqual("connection lost", desk.Printed.Trim(), "and once for the next");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_stopped_rm_says_so_once()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/pack' && for i in $(seq 1 2000); do printf x > \"{remote}/pack/f$i\"; done");
        // A paced link, so the removes cannot all be done before the stop lands
        // (round 4's vet, V34-8).
        await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 256 * 1024 };
        try
        {
            string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
            (Session session, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1");
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);
                    using var stop = new CancellationTokenSource();
                    long sentBefore = relay.ToUpstream;
                    Task run = commands.RunAsync("rm -r pack", 80, stop.Token);
                    await RemovesSentAsync(relay, sentBefore, run, desk);
                    stop.Cancel();

                    await run.WaitAsync(TimeSpan.FromSeconds(60));
                    Assert.AreEqual(1, desk.Printed.Split("stopped").Length - 1, desk.Printed);
                    Assert.IsTrue(desk.ChangedCount >= 1, "the pane was read again");
                    string left = RemoteRun($"if [ -d '{remote}/pack' ]; then ls -A '{remote}/pack' | wc -l; else echo gone; fi").Trim();
                    Assert.AreNotEqual("gone", left, "the pack folder is gone: the stop came after the last remove");
                    int remaining = int.Parse(left, System.Globalization.CultureInfo.InvariantCulture);
                    Assert.IsTrue(remaining > 0, "files are left");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Changing_names_and_rights()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}' && printf a > '{remote}/a.txt' && printf b > '{remote}/b.txt' && printf k > '{remote}/keep.txt'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = _directory, ServerFolder = remote };
                    var commands = new FileCommands(desk);

                    desk.Reset();
                    await commands.RunAsync("pwd", 80, CancellationToken.None);
                    await commands.RunAsync("ls", 80, CancellationToken.None);
                    Assert.AreEqual(0, desk.Changed.Count, "pwd and ls read no pane");

                    desk.Reset();
                    await commands.RunAsync("mkdir d", 80, CancellationToken.None);
                    Assert.AreEqual(1, desk.Changed.Count, "mkdir reads one pane");
                    Assert.IsTrue(desk.Changed[0], "the server's");

                    desk.Reset();
                    await commands.RunAsync("lmkdir d", 80, CancellationToken.None);
                    Assert.AreEqual(1, desk.Changed.Count, "lmkdir reads one pane");
                    Assert.IsFalse(desk.Changed[0], "this PC's");

                    Assert.AreEqual("yes", RemoteRun($"test -d '{remote}/d' && echo yes").Trim());
                    await commands.RunAsync("rename d e", 80, CancellationToken.None);
                    Assert.AreEqual("e", RemoteRun($"test -d '{remote}/e' && echo e || echo d").Trim());

                    desk.Reset();
                    await commands.RunAsync("rename a.txt b.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "b.txt: already there");
                    Assert.AreEqual("a", RemoteRun($"cat '{remote}/a.txt'").Trim());
                    Assert.AreEqual("b", RemoteRun($"cat '{remote}/b.txt'").Trim());

                    await commands.RunAsync("ln -s keep.txt link", 80, CancellationToken.None);
                    Assert.AreEqual("keep.txt", RemoteRun($"readlink '{remote}/link'").Trim());
                    await commands.RunAsync("rename link link2", 80, CancellationToken.None);
                    Assert.AreEqual("keep.txt", RemoteRun($"readlink '{remote}/link2'").Trim(), $"the link is renamed: {desk.Printed}");
                    Assert.AreEqual("k", RemoteRun($"cat '{remote}/keep.txt'").Trim(), "its target stays");

                    // A new file never empties one that is there, on either side.
                    File.WriteAllText(Path.Combine(_directory, "keep.txt"), "mine");
                    Assert.IsFalse((await files.MakeFileAsync(remote, "keep.txt")).Made || (await new LocalFiles().MakeFileAsync(_directory, "keep.txt")).Made, "it was there");
                    Assert.AreEqual("k mine", $"{RemoteRun($"cat '{remote}/keep.txt'").Trim()} {File.ReadAllText(Path.Combine(_directory, "keep.txt"))}", "what is there stays");

                    await commands.RunAsync("chmod 640 a.txt", 80, CancellationToken.None);
                    Assert.AreEqual("640", RemoteRun($"stat -c %a '{remote}/a.txt'").Trim());
                    await commands.RunAsync("chmod 2755 e", 80, CancellationToken.None);
                    Assert.AreEqual("2755", RemoteRun($"stat -c %a '{remote}/e'").Trim());

                    await commands.RunAsync("ln -s a.txt alink", 80, CancellationToken.None);
                    await commands.RunAsync("chmod 600 alink", 80, CancellationToken.None);
                    Assert.AreEqual("600", RemoteRun($"stat -c %a '{remote}/a.txt'").Trim(), "chmod goes through the link");

                    await commands.RunAsync("ln -s ../keep.txt rel", 80, CancellationToken.None);
                    Assert.AreEqual("../keep.txt", RemoteRun($"readlink '{remote}/rel'").Trim(), "the target is kept as typed");

                    await commands.RunAsync("rmdir e", 80, CancellationToken.None);
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/e' && echo here || echo gone").Trim());

                    desk.Reset();
                    await commands.RunAsync("chown 0 a.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "a.txt:");
                    Assert.AreEqual("yes", RemoteRun($"test -f '{remote}/a.txt' && echo yes").Trim(), "the file is still there");

                    desk.Reset();
                    await commands.RunAsync("chgrp 0 a.txt", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "a.txt:");

                    RemoteRun($"mkdir -p '{remote}/taken' '{remote}/full' && printf f > '{remote}/full/inner.txt'");
                    desk.Reset();
                    await commands.RunAsync("mkdir a taken b", 80, CancellationToken.None);
                    Assert.AreEqual("yes", RemoteRun($"test -d '{remote}/a' && test -d '{remote}/b' && echo yes").Trim(), "a and b are made");
                    StringAssert.Contains(desk.Printed, "taken: already there");

                    desk.Reset();
                    await commands.RunAsync("rmdir a full b", 80, CancellationToken.None);
                    Assert.AreEqual("gone", RemoteRun($"test -d '{remote}/a' && echo here || echo gone").Trim(), "a is removed");
                    Assert.AreEqual("gone", RemoteRun($"test -d '{remote}/b' && echo here || echo gone").Trim(), "b is removed after the failure");
                    StringAssert.Contains(desk.Printed, "full: ");

                    desk.Reset();
                    await commands.RunAsync("mkdir -x", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "mkdir: -x is not an option");

                    RemoteRun($"mkdir -p '{remote}/closed/in' '{remote}/b' && chmod 000 '{remote}/closed'");
                    desk.Reset();
                    await commands.RunAsync("rmdir closed/in b", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "closed/in: ");
                    Assert.AreEqual("gone", RemoteRun($"test -e '{remote}/b' && echo here || echo gone").Trim(), "b is removed after the refused name");

                    desk.Reset();
                    await commands.RunAsync("rmdir ful*", 80, CancellationToken.None);
                    StringAssert.Contains(desk.Printed, "full: ");
                    Assert.AreEqual("yes", RemoteRun($"test -d '{remote}/full' && echo yes").Trim(), "full is still there");
                }
            }
        }
        finally
        {
            RemoteRun($"chmod 755 '{remote}/closed'; rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Tab_completes()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}/sub' '{remote}/sp dir' '{remote}/two' '{remote}/case' && printf hello > '{remote}/one.txt' && printf space > '{remote}/my file.txt' && printf in > '{remote}/sub/inner.txt' && printf inner > '{remote}/sp dir/file.txt' && printf m > '{remote}/sub/my file.txt' && printf a > '{remote}/two/sp a.txt' && printf b > '{remote}/two/sp b.txt' && printf A > '{remote}/case/ReadA' && printf B > '{remote}/case/REadB'");
        string local = Path.Combine(_directory, "here");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "down.txt"), "down");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var desk = new TestDesk(new LocalFiles(), files) { HereFolder = local, ServerFolder = remote };
                    var commands = new FileCommands(desk);

                    Completion? folder = await commands.CompleteAsync("cd su", 5);
                    Assert.IsNotNull(folder);
                    Assert.AreEqual("sub/", folder.Text);
                    Assert.AreEqual(3, folder.Start);
                    Assert.AreEqual(2, folder.Length);

                    Completion? quoted = await commands.CompleteAsync("get my", 6);
                    Assert.IsNotNull(quoted);
                    Assert.AreEqual("\"my file.txt\" ", quoted.Text);

                    Completion? here = await commands.CompleteAsync("get one.txt ", 12);
                    Assert.IsNotNull(here);
                    Assert.AreEqual("down.txt ", here.Text);

                    Completion? several = await commands.CompleteAsync("m", 1);
                    Assert.IsNotNull(several);
                    CollectionAssert.Contains(several.Choices.ToList(), "mget");

                    Completion? pwd = await commands.CompleteAsync("pw", 2);
                    Assert.IsNotNull(pwd);
                    Assert.AreEqual("pwd ", pwd.Text);

                    string line = "get sub/in";
                    Completion? nested = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(nested);
                    Assert.AreEqual("get sub/inner.txt ", Apply(line, nested));

                    line = "cd /et";
                    Completion? root = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(root);
                    Assert.AreEqual("cd /etc/", Apply(line, root));

                    line = "get \"sp dir/fi";
                    Completion? quotedFolder = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(quotedFolder);
                    Assert.AreEqual("get \"sp dir/file.txt\" ", Apply(line, quotedFolder));

                    line = "put C:\\Windows\\System3"; // C:\Win would also find a Windows.old
                    Completion? localRoot = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(localRoot);
                    Assert.AreEqual("put C:\\Windows\\System32\\", Apply(line, localRoot));

                    line = "get sub/my";
                    Completion? spaced = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(spaced);
                    Assert.AreEqual("get \"sub/my file.txt\" ", Apply(line, spaced));

                    line = "get two/s";
                    Completion? begun = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(begun);
                    Assert.AreEqual("get \"two/sp ", Apply(line, begun));
                    string opened = Apply(line, begun);
                    Completion? choices = await commands.CompleteAsync(opened, opened.Length);
                    Assert.IsNotNull(choices);
                    Assert.AreEqual(2, choices.Choices.Count, "the two names are offered");
                    Assert.AreEqual(opened, Apply(opened, choices), "the line stays");

                    line = "get case/R";
                    Completion? caseChoices = await commands.CompleteAsync(line, line.Length);
                    Assert.IsNotNull(caseChoices);
                    Assert.AreEqual(2, caseChoices.Choices.Count, "case counts on the server");
                    Assert.AreEqual(line, Apply(line, caseChoices), "the line stays");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    private static string Apply(string line, Completion completion) =>
        line[..completion.Start] + completion.Text + line[(completion.Start + completion.Length)..];

    /// <summary>The file tab as the command line sees it, with a real copy queue.</summary>
    private sealed class TestDesk(LocalFiles here, RemoteFiles server) : IFileDesk
    {
        private readonly List<string> _printed = [];
        private readonly List<bool> _changed = [];
        private readonly CopyQueue _queue = new(here, server);

        public LocalFiles Here { get; } = here;

        public RemoteFiles Server { get; } = server;

        public string HereFolder { get; set; } = here.Home;

        public string ServerFolder { get; set; } = server.Home;

        public bool Closed { get; private set; }

        public string Printed
        {
            get
            {
                lock (_printed)
                {
                    return string.Join("\n", _printed);
                }
            }
        }

        public Task<string?> GoHereAsync(string folder)
        {
            HereFolder = folder;
            return Task.FromResult<string?>(null);
        }

        public Task<string?> GoServerAsync(string folder)
        {
            ServerFolder = folder;
            return Task.FromResult<string?>(null);
        }

        public Task<CopyReport> CopyAsync(IReadOnlyList<CopyItem> items) => _queue.Add(items);

        public int ChangedCount { get; private set; }

        public IReadOnlyList<bool> Changed
        {
            get
            {
                lock (_changed)
                {
                    return [.. _changed];
                }
            }
        }

        public Task ChangedAsync(bool server)
        {
            lock (_changed)
            {
                _changed.Add(server);
            }

            ChangedCount++;
            return Task.CompletedTask;
        }

        public void Print(string text)
        {
            lock (_printed)
            {
                _printed.Add(text);
            }
        }

        public void Clear()
        {
            lock (_printed)
            {
                _printed.Clear();
            }
        }

        public void CloseTab() => Closed = true;

        public void Reset()
        {
            lock (_printed)
            {
                _printed.Clear();
            }

            lock (_changed)
            {
                _changed.Clear();
            }
        }

        public async Task WaitAsync(Func<string, bool> predicate, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < timeout)
            {
                if (predicate(Printed))
                {
                    return;
                }

                await Task.Delay(20);
            }

            throw new AssertFailedException($"timed out waiting for the output: {Printed}");
        }

        public Task CloseAsync() => _queue.CloseAsync();
    }

    [TestMethod]
    public async Task Copies_added_one_after_another_all_arrive()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}'");
        string local = Path.Combine(_directory, "local");
        Directory.CreateDirectory(local);
        for (int i = 0; i < 30; i++)
        {
            File.WriteAllText(Path.Combine(local, $"f{i}.txt"), i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    for (int i = 0; i < 30; i++)
                    {
                        CopyReport report = await queue.Add(
                            [new CopyItem(CopyDirection.ToServer, local, new FileEntry($"f{i}.txt", FileKind.File, 1, DateTime.UtcNow, false), remote)])
                            .WaitAsync(TimeSpan.FromSeconds(30));
                        Assert.AreEqual(1, report.Copied, $"f{i}: {report.Summary}");
                    }

                    int count = int.Parse(RemoteRun($"ls -A '{remote}' | wc -l").Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    Assert.AreEqual(30, count, "all 30 arrived");
                }
            }
        }
        finally
        {
            RemoteRun($"rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task A_locked_file_leaves_no_part()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        RemoteRun($"mkdir -p '{remote}' && printf old > '{remote}/up.txt' && chmod 444 '{remote}/up.txt'");
        string local = Path.Combine(_directory, "local");
        string target = Path.Combine(_directory, "target");
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(local, "up.txt"), "new");
        File.WriteAllText(Path.Combine(target, "up.txt"), "old");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    var queue = new CopyQueue(new LocalFiles(), files);
                    using (var locked = new FileStream(Path.Combine(target, "up.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        CopyReport here = await queue.Add(
                            [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), target, Overwrite: true)])
                            .WaitAsync(TimeSpan.FromSeconds(30));
                        Assert.AreEqual(1, here.Failed.Count, here.Summary);
                        Assert.AreEqual(0, Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories).Length, "no part here");
                    }

                    CopyReport there = await queue.Add(
                        [new CopyItem(CopyDirection.ToServer, local, new FileEntry("up.txt", FileKind.File, 3, DateTime.UtcNow, false), remote, Overwrite: true)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, there.Failed.Count, there.Summary);
                    StringAssert.Contains(there.Failed[0].Reason.ToLowerInvariant(), "denied", there.Summary);
                    Assert.AreEqual("old", RemoteRun($"cat '{remote}/up.txt'").Trim(), "the file is unchanged");

                    // A server file the login cannot open leaves no empty part
                    // and no file (vetting F-1).
                    RemoteRun($"printf secret > '{remote}/locked.txt' && chmod 000 '{remote}/locked.txt'");
                    CopyReport refused = await queue.Add(
                        [new CopyItem(CopyDirection.ToHere, remote, new FileEntry("locked.txt", FileKind.File, 6, DateTime.UtcNow, false), target, Overwrite: true)])
                        .WaitAsync(TimeSpan.FromSeconds(30));
                    Assert.AreEqual(1, refused.Failed.Count, refused.Summary);
                    Assert.AreEqual(
                        0,
                        Directory.GetFiles(target, "*.shh-part", SearchOption.AllDirectories).Length,
                        "a refused download leaves no empty part");
                    Assert.IsFalse(File.Exists(Path.Combine(target, "locked.txt")), "a refused download leaves no file");
                }
            }
        }
        finally
        {
            RemoteRun($"chmod 644 '{remote}/up.txt'; rm -rf '{remote}'");
        }
    }

    [TestMethod]
    public async Task Dragging_out_gives_the_files()
    {
        RequireFixture();
        string remote = $"/tmp/shh-files-{Guid.NewGuid():N}";
        // Idempotent: a folder left locked by an earlier attempt is unlocked
        // and removed first, so the setup cannot fail on its own leftovers
        // (vetting K-14: a failed command is said now).
        RemoteRun($"chmod 700 '{remote}/pack/locked' 2>/dev/null; rm -rf '{remote}'; mkdir -p '{remote}/pack' && mkdir -p '{remote}/pack/locked' && printf x > '{remote}/pack/locked/inside.txt' && chmod 000 '{remote}/pack/locked' && printf a > '{remote}/a.txt' && printf in > '{remote}/pack/in.txt' && " +
            $"printf IN > '{remote}/pack/IN.txt' && printf bad > '{remote}/pack/bad:name' && ln -s in.txt '{remote}/pack/link' && " +
            $"ln -s a.txt '{remote}/to-file' && ln -s pack '{remote}/to-folder' && head -c 20000000 /dev/zero > '{remote}/big.bin'");
        try
        {
            (Session session, _) = await OpenShellAsync(ModernPort, KeyAuth("client_ed25519"));
            await using (session)
            {
                RemoteFiles files = session.OpenFiles(out string? refusal) ?? throw new AssertFailedException(refusal ?? "no files");
                await using (files)
                {
                    IReadOnlyList<FileEntry> listed = await files.ListAsync(remote);
                    FileEntry a = listed.Single(entry => entry.Name == "a.txt");
                    FileEntry pack = listed.Single(entry => entry.Name == "pack");
                    FileEntry toFile = listed.Single(entry => entry.Name == "to-file");
                    FileEntry toFolder = listed.Single(entry => entry.Name == "to-folder");
                    FileEntry big = listed.Single(entry => entry.Name == "big.bin");
                    var drag = new ServerDrag(files, remote, [a, pack, toFile, toFolder, big]);
                    var walked = new List<string?>();
                    drag.Listing += folder =>
                    {
                        lock (walked)
                        {
                            walked.Add(folder);
                        }
                    };
                    int ended = 0;
                    drag.Ended += () => Interlocked.Increment(ref ended);

                    string[] dragged = ["a.txt", "pack", "to-file", "to-folder", "big.bin"];
                    CollectionAssert.AreEqual(dragged, DescriptorNames(drag), "the dragged names before the drop");
                    (IStream before, STGMEDIUM beforeMedium) = Contents(drag, 0);
                    try
                    {
                        Assert.ThrowsExactly<COMException>(
                            () => before.Read(new byte[10], 10, IntPtr.Zero), "a stream does not read before the drop");
                    }
                    finally
                    {
                        ReleaseStgMedium(ref beforeMedium);
                    }

                    drag.Dropped = true;

                    string[] expanded = DescriptorNames(drag);
                    lock (walked)
                    {
                        Assert.IsTrue(walked.Contains($"{remote}/pack"), $"the walk said which folder it read: {string.Join(", ", walked)}");
                        Assert.IsNull(walked[^1], "and when it was done");
                    }

                    Assert.AreEqual(5, expanded.Length, string.Join(" | ", expanded));
                    Assert.AreEqual("a.txt", expanded[0], "the first file");
                    Assert.AreEqual("pack", expanded[1], "the folder");
                    Assert.IsTrue(expanded[2] is "pack\\in.txt" or "pack\\IN.txt", $"the file in the folder: {expanded[2]}");
                    Assert.AreEqual("to-file", expanded[3], "the link to a file");
                    Assert.AreEqual("big.bin", expanded[4], "the big file");
                    string skippedCase = expanded[2] == "pack\\in.txt" ? "pack\\IN.txt" : "pack\\in.txt";
                    IReadOnlyList<CopyProblem> skipped = drag.Skipped;
                    Assert.AreEqual(5, skipped.Count, string.Join(" | ", skipped.Select(problem => $"{problem.Name}: {problem.Reason}")));
                    Assert.AreEqual("already there", skipped.Single(problem => problem.Name == skippedCase).Reason, "the case duplicate");
                    Assert.AreEqual(
                        "the name has a character Windows cannot hold",
                        skipped.Single(problem => problem.Name == "pack\\bad:name").Reason,
                        "the colon");
                    Assert.AreEqual("a link", skipped.Single(problem => problem.Name == "pack\\link").Reason, "the link inside");
                    Assert.AreEqual("a link to a folder", skipped.Single(problem => problem.Name == "to-folder").Reason, "the folder link");
                    Assert.AreEqual("cannot be read", skipped.Single(problem => problem.Name == "pack\\locked").Reason, "the locked folder");

                    Assert.AreEqual(0x80, DescriptorEntry(drag, 0).Attributes, "a file's attributes");
                    Assert.AreEqual(a.Size, DescriptorEntry(drag, 0).Size, "a file's size");
                    Assert.AreEqual(a.Changed.ToFileTimeUtc(), DescriptorEntry(drag, 0).Changed, "a file's changed time");
                    Assert.AreEqual(0x10, DescriptorEntry(drag, 1).Attributes, "a folder's attributes");
                    Assert.AreEqual(20000000, DescriptorEntry(drag, 4).Size, "the big file's size");

                    Assert.AreEqual("a", ReadText(drag, 0), "a.txt's bytes");
                    string kept = expanded[2] == "pack\\in.txt" ? "in" : "IN";
                    Assert.AreEqual(kept, ReadText(drag, 2), "the file in the folder");

                    // A finished file is not opened again: Explorer may read once
                    // more after the last byte, even when the file is gone.
                    string keptName = expanded[2]["pack\\".Length..];
                    (IStream finished, STGMEDIUM finishedMedium) = Contents(drag, 2);
                    try
                    {
                        var finishedBuffer = new byte[64];
                        IntPtr finishedCount = Marshal.AllocHGlobal(sizeof(int));
                        try
                        {
                            finished.Read(finishedBuffer, finishedBuffer.Length, finishedCount);
                            Assert.AreEqual(2, Marshal.ReadInt32(finishedCount), "the file is read to its last byte");
                            RemoteRun($"rm -f '{remote}/pack/{keptName}'");
                            finished.Read(finishedBuffer, finishedBuffer.Length, finishedCount);
                            Assert.AreEqual(0, Marshal.ReadInt32(finishedCount), "a finished file gives 0 bytes");
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(finishedCount);
                        }
                    }
                    finally
                    {
                        ReleaseStgMedium(ref finishedMedium);
                    }

                    Assert.AreEqual("a", ReadText(drag, 3), "the link gives its target's bytes");

                    (IStream bigStream, STGMEDIUM bigMedium) = Contents(drag, 4);
                    try
                    {
                        var buffer = new byte[65536];
                        IntPtr count = Marshal.AllocHGlobal(sizeof(int));
                        try
                        {
                            bigStream.Read(buffer, buffer.Length, count);
                            Assert.AreEqual(buffer.Length, Marshal.ReadInt32(count), "one whole read");
                            RemoteRun($"truncate -s 1000 '{remote}/big.bin'");
                            bool failed = false;
                            for (int i = 0; i < 200 && !failed; i++)
                            {
                                try
                                {
                                    bigStream.Read(buffer, buffer.Length, count);
                                    Assert.AreNotEqual(0, Marshal.ReadInt32(count), "an early end is not S_OK with 0 bytes");
                                }
                                catch (COMException)
                                {
                                    failed = true;
                                }
                            }

                            Assert.IsTrue(failed, "reading a file cut short fails");
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(count);
                        }
                    }
                    finally
                    {
                        ReleaseStgMedium(ref bigMedium);
                    }

                    RemoteRun($"head -c 20000000 /dev/zero > '{remote}/big.bin'");
                    await using var relay = new TcpRelay(ModernPort) { BytesPerSecond = 1024 * 1024 };
                    string[] hostKey = File.ReadAllText(Path.Combine(OutDirectory, "host_ed25519.pub")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    string knownHosts = NewKnownHostsPath($"[127.0.0.1]:{relay.Port} {hostKey[0]} {hostKey[1]}\n");
                    (Session relaySession, _) = await OpenShellAsync(relay.Port, KeyAuth("client_ed25519"), knownHosts: knownHosts, host: "127.0.0.1", ask: _ => false);
                    await using (relaySession)
                    {
                        RemoteFiles relayFiles = relaySession.OpenFiles(out string? relayRefusal) ?? throw new AssertFailedException(relayRefusal ?? "no files");
                        await using (relayFiles)
                        {
                            FileEntry relayBig = (await relayFiles.ListAsync(remote)).Single(entry => entry.Name == "big.bin");
                            var relayDrag = new ServerDrag(relayFiles, remote, [relayBig]);
                            relayDrag.Dropped = true;
                            (IStream stream, STGMEDIUM medium) = Contents(relayDrag, 0);
                            try
                            {
                                var buffer = new byte[65536];
                                IntPtr count = Marshal.AllocHGlobal(sizeof(int));
                                try
                                {
                                    stream.Read(buffer, buffer.Length, count);
                                    Assert.AreEqual(buffer.Length, Marshal.ReadInt32(count), "one read before the drop");
                                    relay.Drop();
                                    bool failed = await Task.Run(() =>
                                    {
                                        for (int i = 0; i < 2000; i++)
                                        {
                                            try
                                            {
                                                stream.Read(buffer, buffer.Length, count);
                                            }
                                            catch (COMException)
                                            {
                                                return true;
                                            }
                                        }

                                        return false;
                                    }).WaitAsync(TimeSpan.FromSeconds(60));
                                    Assert.IsTrue(failed, "reading after the connection dropped fails");
                                }
                                finally
                                {
                                    Marshal.FreeHGlobal(count);
                                }
                            }
                            finally
                            {
                                ReleaseStgMedium(ref medium);
                            }
                        }
                    }

                    drag.Stop();
                    (IStream stopped, STGMEDIUM stoppedMedium) = Contents(drag, 0);
                    try
                    {
                        Assert.ThrowsExactly<COMException>(() => stopped.Read(new byte[10], 10, IntPtr.Zero), "a stopped drag's stream fails");
                    }
                    finally
                    {
                        ReleaseStgMedium(ref stoppedMedium);
                    }

                    Assert.AreEqual(1, ended, "Ended came once");
                    drag.Stop();
                    Assert.AreEqual(1, ended, "Ended does not come twice");
                }
            }
        }
        finally
        {
            RemoteRun($"chmod 700 '{remote}/pack/locked'; rm -rf '{remote}'");
        }
    }

    private static (int Attributes, long Size, long Changed) DescriptorEntry(ServerDrag drag, int index)
    {
        FORMATETC format = DescriptorFormat();
        ((System.Runtime.InteropServices.ComTypes.IDataObject)drag).GetData(ref format, out STGMEDIUM medium);
        try
        {
            IntPtr entry = medium.unionmember + 4 + (592 * index);
            long size = ((long)Marshal.ReadInt32(entry, 64) << 32) | (uint)Marshal.ReadInt32(entry, 68);
            return (Marshal.ReadInt32(entry, 36), size, Marshal.ReadInt64(entry, 56));
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static string[] DescriptorNames(ServerDrag drag)
    {
        FORMATETC format = DescriptorFormat();
        ((System.Runtime.InteropServices.ComTypes.IDataObject)drag).GetData(ref format, out STGMEDIUM medium);
        try
        {
            int count = Marshal.ReadInt32(medium.unionmember);
            var names = new string[count];
            for (int i = 0; i < count; i++)
            {
                names[i] = Marshal.PtrToStringUni(medium.unionmember + 4 + (592 * i) + 72)!;
            }

            return names;
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    private static (IStream Stream, STGMEDIUM Medium) Contents(ServerDrag drag, int index)
    {
        FORMATETC format = new()
        {
            cfFormat = (short)RegisterClipboardFormatW("FileContents"),
            dwAspect = DVASPECT.DVASPECT_CONTENT,
            lindex = index,
            tymed = TYMED.TYMED_ISTREAM,
        };
        ((System.Runtime.InteropServices.ComTypes.IDataObject)drag).GetData(ref format, out STGMEDIUM medium);
        return ((IStream)Marshal.GetObjectForIUnknown(medium.unionmember), medium);
    }

    private static FORMATETC DescriptorFormat() => new()
    {
        cfFormat = (short)RegisterClipboardFormatW("FileGroupDescriptorW"),
        dwAspect = DVASPECT.DVASPECT_CONTENT,
        lindex = -1,
        tymed = TYMED.TYMED_HGLOBAL,
    };

    private static string ReadText(ServerDrag drag, int index)
    {
        (IStream stream, STGMEDIUM medium) = Contents(drag, index);
        try
        {
            using var all = new MemoryStream();
            var buffer = new byte[65536];
            IntPtr count = Marshal.AllocHGlobal(sizeof(int));
            try
            {
                while (true)
                {
                    stream.Read(buffer, buffer.Length, count);
                    int got = Marshal.ReadInt32(count);
                    if (got == 0)
                    {
                        return System.Text.Encoding.UTF8.GetString(all.ToArray());
                    }

                    all.Write(buffer, 0, got);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(count);
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")]
    private static extern uint RegisterClipboardFormatW(string format);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM medium);

    /// <summary>
    /// Waits until the app, running <c>rm -r pack</c> through <paramref name="relay"/>,
    /// has sent its first removes: the bytes it sent since <paramref name="sentBefore"/>
    /// pass what the folder's stat and listing take (a few KB for a few
    /// thousand names) by about 250 removes of 110 bytes each. FileCommands
    /// has no remove count of its own, so its own traffic is the count; no
    /// second connection polls the server (vetting K-16, round 4's vet V34-8).
    /// </summary>
    private static async Task RemovesSentAsync(TcpRelay relay, long sentBefore, Task run, TestDesk desk)
    {
        const long RemovesStarted = 32 * 1024;
        var watch = Stopwatch.StartNew();
        while (relay.ToUpstream - sentBefore < RemovesStarted)
        {
            if (run.IsCompleted)
            {
                throw new AssertFailedException($"rm ended before it had sent its removes ({relay.ToUpstream - sentBefore} bytes): {desk.Printed}");
            }

            if (watch.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new AssertFailedException($"rm sent {relay.ToUpstream - sentBefore} bytes in 60 s: {desk.Printed}");
            }

            await Task.Delay(10);
        }
    }

    private static CopyItem Item(string name, FileKind kind, long size, string from, string to,
        bool overwrite = false, FileWork work = FileWork.Copy, bool ask = false) =>
        new(CopyDirection.OnServer, from, new FileEntry(name, kind, size, DateTime.UtcNow, false), to,
            Overwrite: overwrite, Work: work, Ask: ask);

    private static string Hashes(string folder) =>
        RemoteRun($"cd '{folder}' && find . -type f -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum").Replace("\r", string.Empty);

    private static string Modes(params string[] paths) =>
        string.Join(" ", paths.Select(path => RemoteRun($"stat -c %a '{path}'").Trim()));

    private static async Task<CopyReport> RunCopyAsync(CopyQueue queue, IReadOnlyList<CopyItem> items, TimeSpan timeout) =>
        await queue.Add(items).WaitAsync(timeout);

    private static string Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private static readonly Lock RemoteGate = new();
    private static SshClient? s_remote;

    /// <summary>The one connection all <see cref="RemoteRun"/> commands share: a login for each was some 230 a run.</summary>
    private static SshClient RemoteClient()
    {
        lock (RemoteGate)
        {
            if (s_remote is not { IsConnected: true })
            {
                s_remote?.Dispose();
                using var key = new PrivateKeyFile(KeyPath("client_ed25519"));
                s_remote = new SshClient(TestHost, ModernPort, PasswordUser, key);
                s_remote.Connect();
            }

            return s_remote;
        }
    }

    [ClassCleanup]
    public static void CloseRemote() => s_remote?.Dispose();

    /// <summary>Runs one command on the fixture as <c>sshtest</c>, beside the connections under test.</summary>
    private static string RemoteRun(string command, bool mayFail = false)
    {
        SshClient client = RemoteClient();
        // CreateCommand, not RunCommand: RunCommand already executes, so a
        // further Execute ran every command twice, the first time with no limit
        // (round 4's vet, V12-9). A command that never ends fails in 60 s
        // instead of hanging the test (vetting K-9).
        using SshCommand run = client.CreateCommand(command);
        run.CommandTimeout = TimeSpan.FromSeconds(60);
        string output = run.Execute();
        // A command that failed is said so here, with its own error, instead of
        // passing as an empty result a later assertion reads as "nothing there"
        // (vetting K-14). A check that wants a failure asks for it.
        if (!mayFail && run.ExitStatus != 0)
        {
            throw new AssertFailedException($"`{command}` exited {run.ExitStatus}: {run.Error.Trim()}");
        }

        return output;
    }
}
