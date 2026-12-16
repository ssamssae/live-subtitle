using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace LiveSubtitle;

public partial class App : Application
{
    SubtitleEngine? _engine;
    bool _quit;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        NativeBootstrap.Prepare();
        AppOptions options;
        try
        {
            options = AppOptions.Parse(e.Args);
        }
        catch (ArgumentException)
        {
            Log.Write("bad_args");
            Shutdown(2);
            return;
        }

        if (options.BenchModel != null)
        {
            var path = options.BenchModel;
            int code;
            try
            {
                code = Task.Run(() => QwenTranslator.Bench(path)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Write("bench_failed=" + ex.GetType().Name);
                code = 1;
            }
            Shutdown(code);
            return;
        }

        _engine = new SubtitleEngine(new DispatcherQueue(Dispatcher), options.TestFile, options.Debug || options.TestFile != null);
        var show = options.TestFile == null || options.Show;
        if (show)
        {
            var window = new MainWindow(_engine, persist: options.TestFile == null);
            MainWindow = window;
            window.Closed += (_, _) => Quit(0);
            window.Show();
        }
        if (options.TestFile != null)
        {
            _engine.Finished += () => Quit(_engine.ExitCode);
            _engine.Start();
        }
        else if (options.Autostart)
        {
            _engine.Start();
        }
    }

    void Quit(int code)
    {
        if (_quit) return;
        _quit = true;
        Shutdown(code);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _engine?.Dispose();
        base.OnExit(e);
    }
}

internal sealed class AppOptions
{
    public string? TestFile { get; init; }
    public string? BenchModel { get; init; }
    public bool Debug { get; init; }
    public bool Autostart { get; init; }
    public bool Show { get; init; }

    public static AppOptions Parse(string[] args)
    {
        string? test = null;
        string? bench = null;
        var debug = false;
        var autostart = false;
        var show = false;
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--test-file":
                    test = Need(args, ref i);
                    break;
                case "--bench":
                    bench = Need(args, ref i);
                    break;
                case "--debug":
                    debug = true;
                    break;
                case "--autostart":
                    autostart = true;
                    break;
                case "--show":
                    show = true;
                    break;
                default:
                    throw new ArgumentException(arg.StartsWith('-') ? "option" : "value");
            }
        }
        if (test != null && bench != null) throw new ArgumentException("mode");
        return new AppOptions
        {
            TestFile = test,
            BenchModel = bench,
            Debug = debug,
            Autostart = autostart,
            Show = show,
        };
    }

    static string Need(string[] args, ref int i)
    {
        if (i + 1 >= args.Length) throw new ArgumentException("missing");
        i++;
        return args[i];
    }
}

internal static class Log
{
    static readonly object Gate = new();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, int nNumberOfBytesToWrite, out int lpNumberOfBytesWritten, IntPtr lpOverlapped);

    public static void Write(string line)
    {
        lock (Gate)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(line + "\n");
                var handle = GetStdHandle(-11);
                if (handle != IntPtr.Zero && handle != new IntPtr(-1)
                    && WriteFile(handle, bytes, bytes.Length, out var written, IntPtr.Zero)
                    && written == bytes.Length)
                    return;
            }
            catch { /* no console */ }
            try { Console.WriteLine(line); } catch { /* no console */ }
        }
    }
}
