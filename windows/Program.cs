using System.IO;
using System.Net;

namespace PocketPlayer;

internal static class Program
{
    public static bool IsDevelopment { get; private set; }
    public static int Port => IsDevelopment ? 43199 : 43198;
    public static string Title => IsDevelopment ? "CueRelay Dev" : "CueRelay";
    private static string EventPrefix => IsDevelopment ? @"Local\CueRelay-dev-" : @"Local\CodexPocketPlayer-";

    [STAThread]
    private static void Main(string[] args)
    {
#if CUERELAY_DEV
        IsDevelopment = true;
#else
        IsDevelopment = args.Contains("--development");
#endif
        string openEvent = EventPrefix + "open";
        string stopEvent = EventPrefix + "stop";
        if (args.Contains("--stop"))
        {
            Signal(stopEvent);
            return;
        }
        using var mutex = new Mutex(true, EventPrefix + "run", out var first);
        if (!first)
        {
            Signal(openEvent);
            return;
        }

        ApplicationConfiguration.Initialize();
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            IsDevelopment ? "CueRelay-Dev" : "CodexPocketPlayer");
        try
        {
            Diagnostics.Record("app", "started");
            using var identity = new Identity(directory);
            UiText.Language = identity.Language;
            using var media = new Media(identity);
            var phone = new PhoneRemote(identity);
            using var cancellation = new CancellationTokenSource();
            var discovery = new Discovery(identity.ServiceName, Port);
            var server = RelayServer.Create(identity, media, phone, IsDevelopment, new IPEndPoint(IPAddress.Any, Port));
            server.StartAsync().GetAwaiter().GetResult();
            Diagnostics.Record("server", "listening");
            var watcher = media.Watch(cancellation.Token, () => discovery.Refresh(Network.LocalAddresses()));
            try
            {
                using var open = new EventWaitHandle(false, EventResetMode.AutoReset, openEvent);
                using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, stopEvent);
                var desktop = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                using var tray = new Tray(desktop, identity, media, phone, open, stop, args.Contains("--background"));
                desktop.Run();
            }
            finally
            {
                // The WPF dispatcher is already stopped. Shutdown continuations belong on the pool.
                Task.Run(async () =>
                {
                    cancellation.Cancel();
                    discovery.Stop();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try { await server.StopAsync(timeout.Token); }
                    catch (OperationCanceledException) { }
                    await server.DisposeAsync();
                    try { await watcher; }
                    catch (OperationCanceledException) { }
                }).GetAwaiter().GetResult();
            }
        }
        catch (Exception exception)
        {
            Diagnostics.Record("app", "startup_failed", exception);
            MessageBox.Show(UiText.Text("Не удалось запустить CueRelay.") + "\n" + exception.Message, Title,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return;
        using (handle) handle.Set();
    }
}
