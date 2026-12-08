using System.Text;

namespace AGENTSflow.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        Console.InputEncoding = utf8NoBom;
        Console.OutputEncoding = utf8NoBom;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var app = new CliApplication();
        return await app.RunAsync(args, Console.Out, Console.Error, cts.Token).ConfigureAwait(false);
    }
}
