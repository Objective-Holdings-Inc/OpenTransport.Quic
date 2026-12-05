using System;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.WebTransport.BrowserInterop;

// The command line of the interop server (docs/runbooks/browser-interop.md); the server is KitServer.
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        };

        return await new KitServer(Console.Out, Console.Error).RunAsync(args, stop.Token);
    }
}
