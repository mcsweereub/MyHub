using System.IO;
using System.IO.Pipes;

namespace MyHub.Claude;

/// <summary>
/// "MyHub.exe --mcp-bridge": the stdio MCP server Claude Code starts. It holds no logic or secrets;
/// it just relays bytes between Claude Code (stdin/stdout) and the running MyHub's named pipe.
/// </summary>
public static class McpBridge
{
    public static async Task<int> RunAsync()
    {
        using var pipe = new NamedPipeClientStream(".", HubMcpServer.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(5000); }
        catch
        {
            await Console.Error.WriteLineAsync("MyHub isn't running, so its tools aren't available. Open MyHub and start the chat from there.");
            return 1;
        }

        using var stdin = Console.OpenStandardInput();
        using var stdout = Console.OpenStandardOutput();
        var up = stdin.CopyToAsync(pipe);
        var down = pipe.CopyToAsync(stdout);
        await Task.WhenAny(up, down); // either side closing ends the bridge
        return 0;
    }
}
