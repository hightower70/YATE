using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace YATE.Automation.Mcp;

/// <summary>Offers a <see cref="TvcTools"/> to language models through the Model Context Protocol.</summary>
public static class TvcMcpServer
{
    private const string Instructions =
        """
        YATE emulates the Videoton TV Computer (TVC), a Hungarian Z80 home computer. Time only passes in the emulator while a
        tool runs it, so nothing is missed between calls.

        Usual loop: write a .asm file (sjasmplus syntax, ORG 1A00h or higher, end with RET to return to BASIC), build it,
        load_program (which starts it and stops at its first instruction), set breakpoints, run, then look with screenshot,
        screen_text, registers, memory or audio.

        Addresses are hexadecimal: 1A00, or a bank with an offset such as U2:1000 or VID0:0000, or a symbol, or a source
        line such as main.asm:12. Whole-number parameters are decimal. The TVC runs 50 frames per second.

        Read chapter 2 of the guide tool, the quick start, before writing code: the machine differs from other Z80 computers.
        """;

    /// <summary>Serves until the client disconnects.</summary>
    public static async Task RunAsync(ITransport transport, TvcTools tools, CancellationToken cancellationToken = default)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "yate", Version = typeof(TvcMcpServer).Assembly.GetName().Version!.ToString(3) },
            ServerInstructions = Instructions,
            ToolCollection = [],
            ResourceCollection = [],
        };
        foreach (MethodInfo method in typeof(TvcTools).GetMethods())
        {
            if (method.GetCustomAttribute<McpServerToolAttribute>() is not null)
            {
                options.ToolCollection.Add(McpServerTool.Create(method, tools));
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
}
