using System.Globalization;
using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace YATE.Automation.Mcp;

/// <summary>Offers a <see cref="TvcTools"/> to language models through the Model Context Protocol.</summary>
public static class TvcMcpServer
{
    private const string Instructions =
        """
        YATE emulates the Videoton TV Computer (TVC), a Hungarian Z80 home computer. {0}

        Usual loop: write a .asm file (sjasmplus syntax, ORG 1A00h or higher, end with RET to return to BASIC), build it,
        load_program (which starts it and stops at its first instruction), set breakpoints, run, then look with screenshot,
        screen_text, registers, memory or audio. A TVC BASIC 1.2 program in a .bas file can be compiled the same way with
        build; basic_variables then reads its variables (the last chapter of the guide is about the compiler).

        Addresses are hexadecimal: 1A00, or a bank with an offset such as U2:1000 or VID0:0000, or a symbol, or a source
        line such as main.asm:12. Whole-number parameters are decimal. The TVC runs 50 frames per second.

        Read chapter 2 of the guide tool, the quick start, before writing code: the machine differs from other Z80 computers.
        """;

    private const string HeadlessInstructions =
        "Time only passes in the emulator while a tool runs it, so nothing is missed between calls.";

    private const string LiveInstructions =
        """
        This one is open in a window. The user watches, hears it and may use it at the same time, so look at the state again
        before you rely on it. Everything runs in real time, 50 frames per second: keep single runs short, below 1500 frames.

        After a call the machine is as before: if it was running it runs on, and if it stood still it stands still again.
        Breakpoints, step, go_back and load_program leave it standing. The machine tool can pause it, so that nothing changes between
        your calls, and resume it. load_program and power_on erase what is in the memory; if the user seems to be working
        with the machine, ask before that. If a run was interrupted, the user has probably pressed Stop.
        """;

    /// <summary>Serves until the client disconnects.</summary>
    /// <param name="log">Sees every call, and can refuse it.</param>
    public static async Task RunAsync(ITransport transport, TvcTools tools, ToolCallLog? log = null, CancellationToken cancellationToken = default)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "yate", Version = typeof(TvcMcpServer).Assembly.GetName().Version!.ToString(3) },
            ServerInstructions = string.Format(CultureInfo.InvariantCulture, Instructions, tools.IsLive ? LiveInstructions : HeadlessInstructions),
            ToolCollection = [],
            ResourceCollection = [],
        };
        foreach (MethodInfo method in typeof(TvcTools).GetMethods())
        {
            if (method.GetCustomAttribute<McpServerToolAttribute>() is not null)
            {
                McpServerTool tool = McpServerTool.Create(method, tools);
                options.ToolCollection.Add(log is null ? tool : new LoggedTool(tool, log));
            }
        }

        options.ResourceCollection.Add(McpServerResource.Create(
            () => TvcGuide.FullText,
            new McpServerResourceCreateOptions
            {
                UriTemplate = "yate://guide",
                Name = "TVC programming guide",
                Description = "Z80, sjasmplus, memory map, ports, video, sound and ROM calls of the TVC. The guide tool gives single chapters.",
                MimeType = "text/markdown",
            }));

        await using McpServer server = McpServer.Create(transport, options);
        await server.RunAsync(cancellationToken);
    }

    private sealed class LoggedTool(McpServerTool tool, ToolCallLog log) : DelegatingMcpServerTool(tool)
    {
        public override ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken = default)
        {
            string arguments = string.Join(", ", (request.Params?.Arguments ?? new Dictionary<string, JsonElement>())
                .Select(argument => $"{argument.Key}: {argument.Value}"));

            return log.RunAsync(
                request.Server.ClientInfo?.Name ?? "?", ProtocolTool.Name, arguments, token => base.InvokeAsync(request, token), cancellationToken);
        }
    }
}
