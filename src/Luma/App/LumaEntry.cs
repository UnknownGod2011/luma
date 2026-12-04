using System.IO.Pipes;
using System.Text;
using KeyboardWtf;
using KeyboardWtf.Services.BrowserAutomationV2;
using Luma.Core;

namespace Luma.App;

internal static class LumaEntry
{
    private static Mutex _instance;

    internal static int Run(string[] args)
    {
        // Chrome/Edge native messaging launches this same executable with the extension origin.
        if (BrowserNativeMessagingHost.IsNativeHostInvocation(args))
            return BrowserNativeMessagingHost.Run();

        var command = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal))?.ToLowerInvariant() ?? "--show";
        _instance = new Mutex(initiallyOwned: true, LumaPaths.InstanceMutex, out var created);
        if (!created)
        {
            // Another Luma owns the session; ask it to surface Home (or run the given command).
            Forward(command);
            if (command == "--quit")
            {
                // The installer waits for the running Luma to exit before replacing or removing files.
                try { if (_instance.WaitOne(TimeSpan.FromSeconds(10))) _instance.ReleaseMutex(); }
                catch (AbandonedMutexException) { try { _instance.ReleaseMutex(); } catch { } }
            }
            return 0;
        }
        if (command == "--quit")
        {
            // Used by the installer and uninstaller: nothing is running, so there is nothing to stop.
            _instance.ReleaseMutex();
            _instance.Dispose();
            return 0;
        }

        try
        {
            AppLog.Init();
            Log.Sink = (level, message) =>
            {
                if (level == "ERROR") AppLog.Error(message);
                else if (level == "WARN") AppLog.Warning(message);
                else AppLog.Info(message);
            };
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            System.Windows.Forms.Application.EnableVisualStyles();
            app.DispatcherUnhandledException += (_, e) =>
            {
                AppLog.ErrorWithStack(e.Exception, "Unhandled UI exception");
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.ErrorWithStack(e.ExceptionObject as Exception ?? new Exception("unknown"), "Unhandled exception");
            TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Warning(e.Exception, "Unobserved task exception"); e.SetObserved(); };

            using var runtime = new LumaRuntime(app.Dispatcher);
            app.Startup += (_, _) =>
            {
                runtime.Start(command);
                StartActivationListener(runtime);
            };
            return app.Run();
        }
        finally
        {
            try { _instance.ReleaseMutex(); } catch { }
            _instance.Dispose();
        }
    }

    private static void Forward(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", LumaPaths.ActivationPipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1500);
            var bytes = Encoding.UTF8.GetBytes(command.Length <= 32 ? command : "--show");
            pipe.Write(bytes);
        }
        catch
        {
            // The running instance may be shutting down; nothing else to do.
        }
    }

    private static void StartActivationListener(LumaRuntime runtime)
    {
        _ = Task.Run(async () =>
        {
            while (!runtime.IsDisposed)
            {
                try
                {
                    using var server = new NamedPipeServerStream(LumaPaths.ActivationPipe, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(runtime.Lifetime);
                    var buffer = new byte[64];
                    var read = await server.ReadAsync(buffer, runtime.Lifetime);
                    var command = Encoding.UTF8.GetString(buffer, 0, read);
                    runtime.Dispatch(() => runtime.HandleActivation(command));
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    AppLog.Warning(ex, "Activation pipe failed");
                    await Task.Delay(500);
                }
            }
        });
    }
}
