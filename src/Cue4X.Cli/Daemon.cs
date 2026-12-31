using System.CommandLine;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cue4X.Core;
using Microsoft.Win32.SafeHandles;

namespace Cue4X.Cli;

internal static class Daemon
{
    internal sealed class Unavailable(string stage = "startup") : Exception
    {
        public string Stage => stage;
    }
    internal static bool Supported => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static readonly Guid Build = typeof(Daemon).Module.ModuleVersionId;
    private static readonly string AssemblyFile = typeof(Daemon).Assembly.Location;
    private static readonly int Session = Process.GetCurrentProcess().SessionId;
    internal static readonly string Name = !OperatingSystem.IsWindows() ? "" : "Cue4X-" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{WindowsIdentity.GetCurrent().User}|{Session}|{AssemblyFile.ToUpperInvariant()}|{Environment.ProcessPath}")));

    private sealed record Request(Guid Build, string Action, string? Profile = null, bool Saved = false,
        Search.Filter? Filter = null, Inspect.Query? Inspection = null, string[]? Fields = null, string? Id = null, Export.Query? Export = null, Preview.Query? Preview = null, Versions.Query? Inventory = null, bool ProbeMappings = false, string? IndexHome = null, int Start = 0, int Count = 100, bool FailedOnly = false);
    internal sealed record Reply(bool Running, int Opens = 0, int Hits = 0, MountInfo? Info = null,
        bool Mismatch = false, Search.Page? Page = null, bool TimedOut = false, Inspect.Page? Inspection = null, JobQueue.Response? Jobs = null, Export.Result? Export = null, Preview.Result? Preview = null, bool More = false)
    {
        internal Artifact[]? Receipts() => Export?.Items ?? Jobs?.Data?.Receipts;

        internal Reply WithReceipts(Artifact[] items, bool more) => this switch
        {
            { Export: { } result } => this with { More = more, Export = result with { Items = items } },
            { Jobs: { Data: { } data } jobs } => this with { More = more, Jobs = jobs with { Data = data with { Receipts = items } } },
            _ => throw new InvalidDataException()
        };
    }

    public static Command Create()
    {
        var group = new Command("daemon", "Manage the local Windows x64 mount process.");
        foreach (var action in new[] { "status", "stop", "restart" })
        {
            var command = new CliCommand(action, action switch
            {
                "status" => "Check the local process without starting it.",
                "stop" => "Release mounts and stop the local process.",
                _ => "Stop the local process and start a fresh instance."
            }, $"cue4x daemon {action}", new { running = "boolean", opens = "integer", hits = "integer" })
            {
                Errors = ["invalid_argument", "daemon_unavailable", "internal"],
                Recovery = "Check daemon_unavailable stage. Transient pre-send I/O can reconnect once. Check jobs and receipts after send or response failures."
            };
            command.SetAction(_ => Control(action));
            group.Add(command);
        }
        return group;
    }

    public static int Error(Unavailable failure) =>
        new ConversionError("daemon_unavailable", "Local daemon unavailable or incompatible.",
            failure.Stage switch
            {
                "send" or "response" => "The operation may have run. Check jobs list, receipts, manifest and output before retrying.",
                "version" => "Finish active jobs, then run cue4x daemon restart with the current CLI.",
                "request" => "Reduce the input size and check the command options.",
                _ => "Check daemon status. For independent reads use --no-daemon."
            }, failure.Stage).Write(Exit.Unavailable);

    private static int Control(string action)
    {
        try
        {
            if (!Supported)
                return Error(new Unavailable());
            var reply = Exchange(new Request(Build, action == "restart" ? "stop" : action), false, default);
            if (action == "restart")
                reply = Exchange(new Request(Build, "status"), true, default);
            return Output.Json(new { reply.Running, reply.Opens, reply.Hits });
        }
        catch (Unavailable failure) { return Error(failure); }
    }

    public static JobQueue.Response Jobs(string action, CancellationToken token, string? id = null,
        string? selection = null, Search.Filter? filter = null, string[]? fields = null, Versions.Query? inventory = null, Export.Query? export = null, int start = 0, int count = 100, bool failedOnly = false)
    {
        if (!Supported) throw new Unavailable();
        var request = new Request(Build, action, selection == null ? null : Profiles.Location(selection),
            selection != null && !selection.EndsWith(".json", StringComparison.OrdinalIgnoreCase), filter, Fields: fields, Id: id, Inventory: inventory, Export: export, IndexHome: Profiles.ConfigHome, Start: start, Count: count, FailedOnly: failedOnly);
        var reply = Exchange(request, action is "submit" or "inventory", token);
        if (!reply.Running)
            return action == "list" ? new(Items: []) : new(Error: "not_found");
        return reply.Jobs ?? throw new Unavailable("response");
    }

    public static (MountInfo Info, Search.Page? Page, Inspect.Page? Inspection, Export.Result? Export, Preview.Result? Preview) Query(string selection, LocalProfile settings,
        bool independent, Search.Filter? filter, CancellationToken cancellation, Inspect.Query? inspection = null, Export.Query? export = null, Preview.Query? preview = null, bool probeMappings = false, int explainStart = 0, int explainCount = 0)
    {
        var file = Profiles.Location(selection);
        var indexHome = inspection?.Incoming == true || settings.Game == "GAME_CrystalOfAtlan" ? Profiles.ConfigHome : null;
        if (independent || !Supported)
        {
            // Upstream texture decoders can unpack native DLLs relative to the process directory.
            // All caller paths have been resolved. Mirror the daemon's working directory.
            if (preview != null || export != null)
            {
                Environment.CurrentDirectory = AppContext.BaseDirectory;
            }
            using var session = new MountSession();
            if (explainCount > 0)
                return (session.Explain(settings, explainStart, explainCount, cancellation), null, null, null, null);
            return session.Use(settings, (mount, index) => (probeMappings ? MappingProbe.Run(settings, mount.Info, cancellation) : mount.Info, filter?.Find(mount, index, cancellation), inspection?.Read(mount, index, cancellation, indexHome == null ? null : IndexBuild.Location(file, settings, indexHome)), export?.Run(settings, mount, index, cancellation), preview?.Run(settings, mount, index)), cancellation);
        }

        var saved = !selection.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        var request = new Request(Build, preview != null ? "preview" : export != null ? "export" : inspection != null ? "inspect" : filter == null ? "info" : "search", file, saved, filter, inspection, Export: export, Preview: preview, ProbeMappings: probeMappings, IndexHome: indexHome, Start: explainStart, Count: explainCount);
        var reply = Exchange(request, true, cancellation);
        if (reply.TimedOut)
            throw new RegexMatchTimeoutException();
        return (reply.Info ?? throw new InvalidDataException(), reply.Page, reply.Inspection, reply.Export, reply.Preview);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Attributes, Flags;
        public short Show, ReservedSize;
        public IntPtr ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string app, StringBuilder args, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private static void Start()
    {
        // Keep inherited test runner and caller pipes out of the background process.
        var host = Environment.ProcessPath!;
        var args = new StringBuilder($"\"{host}\" ");
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            args.Append($"\"{AssemblyFile}\" ");
        args.Append("--serve-local");
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        const uint createNoWindow = 0x08000000;
        if (!CreateProcess(host, args, IntPtr.Zero, IntPtr.Zero, false, createNoWindow,
                IntPtr.Zero, AppContext.BaseDirectory, ref startup, out var process))
            throw new Unavailable();
        CloseHandle(process.Thread);
        CloseHandle(process.Process);
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    private static Process Peer(PipeStream pipe)
    {
        int pid;
        var known = pipe is NamedPipeClientStream
            ? GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid)
            : GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid);
        if (!known)
            throw new Unavailable("handshake");
        var peer = Process.GetProcessById(pid);
        if (peer.SessionId == Session && string.Equals(peer.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
            return peer;
        peer.Dispose();
        throw new Unavailable("handshake");
    }

    private static Reply Exchange(Request request, bool launch, CancellationToken cancellation)
    {
        for (var attempt = 0; ; attempt++)
        {
            var stage = "startup";
            try
            {
                cancellation.ThrowIfCancellationRequested();
                return ExchangeOnce(request, launch, cancellation, ref stage);
            }
            catch (Exception error) when (attempt == 0 && !cancellation.IsCancellationRequested &&
                stage is "connect" or "handshake" && error is IOException or TimeoutException)
            {
                // The server may have expired between discovery and its greeting.
                // Open a fresh pipe once. Never retry after starting the first write.
            }
            catch (Unavailable) { throw; }
            catch (Exception) { throw new Unavailable(stage); }
        }
    }

    private static Reply ExchangeOnce(Request request, bool launch, CancellationToken cancellation, ref string stage)
    {
        using var client = new NamedPipeClientStream(".", Name, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var gate = new Mutex(false, Name + "-startup");
        try
        {
            if (!gate.WaitOne(30000))
                throw new Unavailable();
        }
        catch (AbandonedMutexException) { }
        try
        {
            if (Mutex.TryOpenExisting(Name + "-owner", out var existing))
                existing.Dispose();
            else
            {
                if (!launch)
                    return new Reply(false);
                Start();
            }
            stage = "connect";
            client.ConnectAsync(30000, cancellation).GetAwaiter().GetResult();
            stage = "handshake";
            using var peer = Peer(client);
            if (!OperatingSystem.IsWindows())
                throw new Unavailable();
            client.ReadMode = PipeTransmissionMode.Message;
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            handshake.CancelAfter(TimeSpan.FromSeconds(5));
            var version = Read<Guid>(client, handshake.Token);
            if (version != Build && request.Action != "stop")
                throw new Unavailable("version");
            stage = "request";
            var payload = JsonSerializer.SerializeToUtf8Bytes(request);
            if (payload.Length > MaxMessage)
                throw new Unavailable("request");
            cancellation.ThrowIfCancellationRequested();
            stage = "send";
            client.Write(payload);
            stage = "response";
            var reply = Receive(() => Read<Reply>(client, cancellation));
            if (reply.Mismatch) throw new Unavailable("version");
            if (!reply.Running && !peer.WaitForExit(5000)) throw new Unavailable("response");
            return reply;
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    // Export frames belong to one exchange. A continuation never resubmits the request.
    internal static IEnumerable<byte[]> Frames(Reply reply)
    {
        var rows = reply.Receipts();
        if (rows == null || rows.Length == 0)
        {
            yield return JsonSerializer.SerializeToUtf8Bytes(reply);
            yield break;
        }
        for (var offset = 0; offset < rows.Length;)
        {
            var size = Math.Min(100, rows.Length - offset);
            while (true)
            {
                var items = rows.AsSpan(offset, size).ToArray();
                var frame = reply.WithReceipts(items, offset + size < rows.Length);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(frame);
                if (bytes.Length <= MaxMessage)
                {
                    yield return bytes;
                    offset += size;
                    break;
                }
                if (size == 1) throw new InvalidDataException();
                size /= 2;
            }
        }
    }

    internal static Reply Receive(Func<Reply> read)
    {
        var first = read();
        if (!first.More) return first;
        var rows = new List<Artifact>();
        var frame = first;
        while (true)
        {
            var items = frame.Receipts();
            if (items == null || items.Length == 0 || rows.Count + items.Length > BatchInput.MaxItems)
                throw new InvalidDataException();
            rows.AddRange(items);
            if (!frame.More) break;
            frame = read();
        }
        return first.WithReceipts(rows.ToArray(), false);
    }

    // A UTF-8 input list can expand during JSON escaping. Grow only as data arrives.
    private const int MaxMessage = 32 * 1024 * 1024;

    private static T Read<T>(PipeStream pipe, CancellationToken cancellation)
    {
        var buffer = new byte[65536];
        var count = 0;
        do
        {
            if (count == buffer.Length)
            {
                if (typeof(T) == typeof(Guid) || count >= MaxMessage)
                    throw new InvalidDataException();
                Array.Resize(ref buffer, count * 2);
            }
            var n = pipe.ReadAsync(buffer.AsMemory(count), cancellation).AsTask().GetAwaiter().GetResult();
            if (n == 0)
                throw new EndOfStreamException();
            count += n;
        } while (!pipe.IsMessageComplete);
        return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, count)) ?? throw new InvalidDataException();
    }

    public static int Serve()
    {
        if (!OperatingSystem.IsWindows())
            return 1;
        using var owner = new Mutex(true, Name + "-owner", out var first);
        if (!first)
            return 1;
        using var mounts = new MountSession();
        using var background = new MountSession();
        using var jobs = new JobQueue();
        var idle = Stopwatch.StartNew();
        var lifetime = TimeSpan.FromSeconds(30);
        while (jobs.Idle(idle.Elapsed) < lifetime)
        {
            using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var remaining = lifetime - jobs.Idle(idle.Elapsed);
            if (remaining <= TimeSpan.Zero)
                return 0;
            using var wait = new CancellationTokenSource(remaining);
            try
            {
                pipe.WaitForConnectionAsync(wait.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { continue; }

            try
            {
                using var peer = Peer(pipe);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(Build), timeout.Token).AsTask().GetAwaiter().GetResult();
                var request = Read<Request>(pipe, timeout.Token);
                var cancellation = CancellationToken.None;
                if (request.Inspection != null)
                {
                    var disconnected = new CancellationTokenSource();
                    cancellation = disconnected.Token;
                    peer.Exited += (_, _) => disconnected.Cancel();
                    peer.EnableRaisingEvents = true;
                }
                var reply = Handle(request, mounts, jobs, background, cancellation);
                if (!reply.Mismatch && request.Action is not ("status" or "stop"))
                    idle.Restart();
                foreach (var frame in Frames(reply))
                {
                    using var write = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    pipe.WriteAsync(frame, write.Token).AsTask().GetAwaiter().GetResult();
                }
                if (!reply.Running)
                    return 0;
            }
            catch (Exception) { mounts.Dispose(); }
        }
        return 0;
    }

    private static LocalProfile ReadProfile(Request request)
    {
        var file = request.Profile!;
        if (!Path.IsPathFullyQualified(file) || !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            file.AsSpan(2).Contains(':') || LocalProfile.Resolve(file, AppContext.BaseDirectory, "file") != file)
            throw new InvalidDataException();
        var profile = request.Saved ? Profiles.ReadSavedLocation(file) : LocalProfile.Read(file);
        return profile with { IndexHome = request.IndexHome ?? Profiles.ConfigHome };
    }

    private static Reply Handle(Request request, MountSession mounts, JobQueue jobs, MountSession background, CancellationToken cancellation)
    {
        if (request.Action == "stop")
        {
            jobs.Dispose();
            mounts.Dispose();
            return new Reply(false);
        }
        if (request.Build != Build)
            return new Reply(true, Mismatch: true);

        if (request.Action is "list" or "job-status" or "cancel" or "result")
            return new Reply(true, Jobs: jobs.Read(request.Action, request.Id, request.Start, request.Count, request.FailedOnly));
        if (request.Action == "submit" && request.Export is { } exportQuery)
            return new Reply(true, Jobs: jobs.Submit((token, progress) =>
            {
                var profile = ReadProfile(request);
                return background.Use(profile, (mount, index) =>
                {
                    var result = exportQuery.Run(profile, mount, index, token, progress);
                    if (result.Error != null && result.Items == null) throw new JobQueue.SearchFailure(result.Error, result.Unavailable, result.MountChange, result.Hint);
                    return new JobQueue.Result(Receipts: result.Items, Skipped: result.Unavailable, ReceiptError: result.Error, ReceiptHint: result.Hint);
                }, token);
            }, exportQuery.Format));
        if (request.Action is "submit" or "inventory" && request.Inventory is { } query)
        {
            if (request.Action == "submit")
                return new Reply(true, Jobs: jobs.Submit((token, progress) =>
                {
                    var result = Versions.Execute(query, ReadProfile(request), background, token, progress);
                    return result.Data ?? throw new JobQueue.SearchFailure(result.Error!);
                }));
            try { return new Reply(true, Jobs: Versions.Execute(query, ReadProfile(request), mounts, default, _ => { })); }
            catch (Exception) { return new Reply(true, Jobs: new(Error: "mount_failed")); }
        }
        if (request.Action == "submit" && request.Filter is { Offset: >= 0, Size: >= 1 and <= 100 } filter &&
            request.Fields is { Length: >= 1 } fields && fields.All(field => Search.SelectableFields.Contains(field)))
        {
            return new Reply(true, Jobs: jobs.Submit((token, progress) =>
                background.Use(ReadProfile(request), (mount, index) =>
                {
                    var page = filter.Find(mount, index, token, progress);
                    if (page == null) throw new JobQueue.SearchFailure("stale_cursor", change: new(filter.Version, mount.Info.Version));
                    if (filter.Offset > 0 && page.Rows.Length == 0) throw new JobQueue.SearchFailure("invalid_cursor");
                    return new JobQueue.Result(mount.Info, page, fields, filter.Key(fields), filter.Offset, filter.Size);
                }, token)));
        }

        MountInfo? info = null;
        Search.Page? page = null;
        Inspect.Page? inspection = null;
        Export.Result? export = null;
        Preview.Result? preview = null;
        if (request.Action is "preview" or "info" or "search" or "inspect" or "export")
        {
            try
            {
                var profile = ReadProfile(request);
                if ((request.Action == "search") != (request.Filter != null) ||
                    (request.Action == "preview") != (request.Preview != null) ||
                    (request.Action == "export") != (request.Export != null) ||
                    (request.Action == "inspect") != (request.Inspection != null))
                    throw new InvalidDataException();
                if (request.Action == "info" && request.Count is > 0 and <= 100)
                    info = mounts.Explain(profile, request.Start, request.Count, cancellation);
                else if (request.ProbeMappings && request.Action == "info")
                {
                    lock (jobs.SerializationGate)
                        info = mounts.Use(profile, (mount, _) => MappingProbe.Run(profile, mount.Info, cancellation), cancellation);
                }
                else
                {
                    (info, page, inspection, export, preview) = mounts.Use(profile, (mount, index) =>
                        (mount.Info, request.Filter?.Find(mount, index), request.Inspection?.Read(mount, index, cancellation, IndexBuild.Location(request.Profile!, profile, request.IndexHome)), request.Export?.Run(profile, mount, index), request.Preview?.Run(profile, mount, index)));
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return new Reply(true, TimedOut: true);
            }
            catch (Exception) { mounts.Dispose(); }
        }
        else if (request.Action != "status")
            throw new InvalidDataException();
        return new Reply(true, mounts.Opens, mounts.Hits, info, Page: page, Inspection: inspection, Export: export, Preview: preview);
    }
}
