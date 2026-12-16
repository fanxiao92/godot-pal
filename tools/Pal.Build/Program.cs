using System.Text;
using Pal.Build.Cli;
using Pal.Build.Core;

#pragma warning disable RS0030 // Entry point protocol boundary for Console TextReader/TextWriter binding (ADR-0018).
var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.OutputEncoding = utf8NoBom;
try
{
    Console.InputEncoding = utf8NoBom;
}
catch (IOException)
{
    // Stdin may not be attached in non-interactive hosts.
}

var stdin = Console.In;
var stdout = Console.Out;
var stderr = Console.Error;
#pragma warning restore RS0030

using var loggingHost = CliLoggingHost.Create(stderr);
var io = new PalCliIo(stdin, stdout, stderr, loggingHost.LoggerFactory, loggingHost.PathRedactor);
return await PalCliApp.RunAsync(args, io).ConfigureAwait(false);
