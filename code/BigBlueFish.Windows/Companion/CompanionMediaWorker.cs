using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BigBlueFish.Windows;

// Native decoder failures (including heap corruption) must not terminate the desktop companion.
// Only raw frames and playback commands cross this private, per-player connection. No screenshots,
// model inputs or user messages enter it. A single worker is reused between clips.
internal sealed class CompanionMediaWorker : IDisposable
{
    const int Capacity = 1280 * 720 * 4;
    const int Hello = 0x46495348;
    readonly object gate = new();
    readonly CompanionJob job = new();
    readonly string mapName = "Local\\BigBlueFish.Frames." + Guid.NewGuid().ToString("N");
    readonly MemoryMappedFile mapping;
    readonly MemoryMappedViewAccessor view;
    Process? process;
    BinaryWriter? commands;
    Stream? replies;
    bool disposed;

    internal CompanionMediaWorker()
    {
        mapping = MemoryMappedFile.CreateNew(mapName, Capacity);
        view = mapping.CreateViewAccessor();
    }

    internal int? ProcessId { get { lock (gate) return process?.Id; } }

    async Task StartAsync(CancellationToken token)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process != null) return;
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BigBlueFish.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                WorkingDirectory = Environment.CurrentDirectory
            };
            start.ArgumentList.Add("--media-worker"); start.ArgumentList.Add(mapName);
            process = Process.Start(start) ?? throw new IOException("无法启动动画解码进程。");
            if (!job.Attach(process)) { Abort(); throw new IOException("无法管理动画解码进程。"); }
            commands = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8, leaveOpen: true);
            replies = process.StandardOutput.BaseStream;
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            if (await ReadIntAsync(timeout.Token) != Hello) throw new IOException("动画解码连接无效。");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { Abort(); throw new TimeoutException("动画解码进程未能就绪。"); }
        catch { Abort(); throw; }
    }

    internal async Task OpenAsync(string file, bool hardware, int width, int height, double start, double? end, double rate, CancellationToken token)
    {
        await StartAsync(token);
        await RequestAsync(() =>
        {
            commands!.Write(1); commands.Write(file); commands.Write(hardware);
            commands.Write(width); commands.Write(height); commands.Write(start);
            commands.Write(end ?? double.NaN); commands.Write(rate);
        }, token, 15);
    }

    internal Task PauseAsync(bool paused, CancellationToken token) => RequestAsync(() =>
    { commands!.Write(3); commands.Write(paused); }, token);

    internal async Task<double?> ReadAsync(byte[] pixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Consume each response in full before honoring a clip change; abandoning a partially
        // read response would corrupt the next command and needlessly restart a healthy worker.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            commands!.Write(2); commands.Flush();
            int status = await ResponseAsync(timeout.Token);
            if (status == 2) return null;
            if (status == 0) return double.NaN;
            if (status != 1) throw new IOException("动画帧协议无效。");
            var stamp = new byte[8];
            await replies!.ReadExactlyAsync(stamp, timeout.Token);
            CopyPixels(pixels);
            return BitConverter.ToDouble(stamp);
        }
        catch (OperationCanceledException) { Abort(); throw new TimeoutException("动画解码进程没有返回画面。"); }
        catch { Abort(); throw; }
    }

    internal Task CloseAsync()
    {
        lock (gate) { if (process == null || disposed) return Task.CompletedTask; }
        return RequestAsync(() => commands!.Write(4), CancellationToken.None);
    }

    async Task RequestAsync(Action write, CancellationToken token, int seconds = 5)
    {
        token.ThrowIfCancellationRequested();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            write(); commands!.Flush();
            if (await ResponseAsync(timeout.Token) != 1) throw new IOException("动画解码请求失败。");
        }
        catch (OperationCanceledException) { Abort(); throw new TimeoutException("动画解码进程没有完成请求。"); }
        catch { Abort(); throw; }
    }

    async Task<int> ReadIntAsync(CancellationToken token)
    {
        var data = new byte[4];
        await replies!.ReadExactlyAsync(data, token);
        return BitConverter.ToInt32(data);
    }

    async Task<int> ResponseAsync(CancellationToken token)
    {
        int result = await ReadIntAsync(token);
        if (result == -1) throw new DecoderException(await ReadIntAsync(token));
        return result;
    }

    sealed class DecoderException : IOException
    {
        internal DecoderException(int result) : base("动画解码进程未能完成请求。") => HResult = result;
    }

    unsafe void CopyPixels(byte[] pixels)
    {
        byte* data = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
        try
        {
            fixed (byte* destination = pixels)
                Buffer.MemoryCopy(data + view.PointerOffset, destination, pixels.Length, pixels.Length);
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    void Abort()
    {
        lock (gate)
        {
            var child = process; process = null;
            if (child != null)
            {
                try
                {
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    else if (child.ExitCode != 0) DiagnosticLog.Write(DiagnosticEvent.AnimationFailed, state: "decoder_exit", error: new DecoderException(child.ExitCode));
                }
                catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                child.Dispose();
            }
            try { commands?.Dispose(); } catch (IOException) { }
            commands = null;
            try { replies?.Dispose(); } catch (IOException) { }
            replies = null;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true; Abort(); job.Dispose(); view.Dispose(); mapping.Dispose();
        }
    }

    // Runs before application data migration, single-instance locks, tray setup or WPF windows.
    internal static int Run(string name)
    {
        SetErrorMode(3); // A native fault must return control to the parent without an interactive crash dialog.
        using var memory = MemoryMappedFile.OpenExisting(name);
        using var target = memory.CreateViewAccessor();
        using var input = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8);
        CompanionMediaStream? stream = null;
        output.Write(Hello); output.Flush();
        try
        {
            while (true)
            {
                int command;
                try { command = input.ReadInt32(); } catch (EndOfStreamException) { break; }
                try
                {
                    switch (command)
                    {
                        case 1:
                            string file = input.ReadString(); bool hardware = input.ReadBoolean();
                            int width = input.ReadInt32(), height = input.ReadInt32();
                            double start = input.ReadDouble(), end = input.ReadDouble(), rate = input.ReadDouble();
                            if (width is < 1 or > 1280 || height is < 1 or > 720 || width * height * 4 > Capacity)
                                throw new InvalidDataException("动画尺寸无效。");
                            stream?.Dispose(); stream = null;
                            CompanionMedia.Initialize();
                            if (hardware && !CompanionMedia.HardwareAvailable) throw new NotSupportedException("硬件解码不可用。");
                            stream = new(file, hardware, width, height, start, double.IsNaN(end) ? null : end, rate);
                            output.Write(1); break;
                        case 2:
                            if (stream == null) throw new InvalidOperationException();
                            using (var frame = stream.Read())
                            {
                                if (frame == null) output.Write(stream.Ended ? 2 : 0);
                                else
                                {
                                    Copy(frame, target);
                                    output.Write(1); output.Write(frame.Seconds);
                                }
                            }
                            break;
                        case 3:
                            bool paused = input.ReadBoolean();
                            if (stream == null) throw new InvalidOperationException();
                            stream.SetPaused(paused); output.Write(1); break;
                        case 4:
                            stream?.Dispose(); stream = null; output.Write(1); break;
                        default: return 2;
                    }
                }
                catch (Exception error)
                {
                    output.Write(-1); output.Write(error.HResult);
                }
                output.Flush();
            }
        }
        finally { stream?.Dispose(); }
        return 0;
    }

    static unsafe void Copy(CompanionMediaFrame frame, MemoryMappedViewAccessor target)
    {
        byte* data = null;
        target.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
        try
        {
            data += target.PointerOffset;
            for (int y = 0; y < frame.Height; y++)
                Buffer.MemoryCopy((byte*)frame.Data + y * frame.Stride, data + y * frame.Width * 4,
                    frame.Width * 4, frame.Width * 4);
        }
        finally { target.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);
}
