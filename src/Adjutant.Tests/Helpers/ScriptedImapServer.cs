using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using MailKit.Net.Imap;
using MailKit.Security;

namespace Adjutant.Tests.Helpers;

/// <summary>
/// A minimal IMAP server on loopback, so folder lookup runs through the real MailKit client. It
/// has the given folders, all empty, with case-sensitive names, and serves one connection.
/// </summary>
internal sealed class ScriptedImapServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly (string Name, string Attributes)[] _folders;
    private readonly string _capabilities;
    private readonly string _namespacePrefix;
    private readonly Task _session;

    public ScriptedImapServer(
        (string Name, string Attributes)[] folders, bool specialUse = false, string namespacePrefix = "")
    {
        _folders = [("INBOX", ""), .. folders];
        _capabilities = "IMAP4rev1 NAMESPACE UIDPLUS" + (specialUse ? " SPECIAL-USE" : "");
        _namespacePrefix = namespacePrefix;
        _listener.Start();
        _session = ServeAsync();
    }

    /// <summary>The folders that messages were appended to, in order.</summary>
    public List<string> Appended { get; } = [];

    /// <summary>The folders that messages were copied to, in order. The server has no MOVE, so a move is a copy.</summary>
    public List<string> Copied { get; } = [];

    /// <summary>The folders that were opened, in order.</summary>
    public List<string> Opened { get; } = [];

    public async Task<ImapClient> ConnectAsync(CancellationToken ct)
    {
        var client = new ImapClient();
        await client.ConnectAsync("127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port, SecureSocketOptions.None, ct);
        await client.AuthenticateAsync("user", "pw", ct);
        return client;
    }

    public void Dispose()
    {
        _listener.Stop();
        // Surfaces a failure in the script itself; a closed connection is not one.
        if (_session.IsFaulted && _session.Exception!.InnerException is not (IOException or SocketException))
            _session.GetAwaiter().GetResult();
    }

    private async Task ServeAsync()
    {
        using var tcp = await _listener.AcceptTcpClientAsync();
        using var reader = new StreamReader(tcp.GetStream(), Encoding.Latin1);
        await using var writer = new StreamWriter(tcp.GetStream(), Encoding.Latin1) { NewLine = "\r\n", AutoFlush = true };

        await writer.WriteLineAsync($"* OK [CAPABILITY {_capabilities}] ready");
        while (await reader.ReadLineAsync() is { } line)
        {
            var parts = line.Split(' ', 3);
            var (tag, command, args) = (parts[0], parts[1], parts.Length > 2 ? parts[2] : "");
            var ok = "done";
            switch (command)
            {
                case "CAPABILITY":
                    await writer.WriteLineAsync($"* CAPABILITY {_capabilities}");
                    break;
                case "NAMESPACE":
                    await writer.WriteLineAsync($"* NAMESPACE ((\"{_namespacePrefix}\" \".\")) NIL NIL");
                    break;
                case "LIST":
                    foreach (var (name, attributes) in _folders.Where(f => Lists(args, f)))
                        await writer.WriteLineAsync($"* LIST ({attributes}) \".\" \"{name}\"");
                    break;
                case "SELECT" or "EXAMINE":
                    Opened.Add(args.Trim('"'));
                    await writer.WriteLineAsync("* FLAGS (\\Seen \\Draft)");
                    await writer.WriteLineAsync("* 0 EXISTS");
                    await writer.WriteLineAsync("* OK [UIDVALIDITY 1] valid");
                    await writer.WriteLineAsync("* OK [PERMANENTFLAGS (\\Seen \\Draft \\*)] flags");
                    ok = command == "SELECT" ? "[READ-WRITE] done" : "[READ-ONLY] done";
                    break;
                case "APPEND":
                    Appended.Add(Regex.Match(args, "^\"?([^\" ]+)").Groups[1].Value);
                    var size = int.Parse(Regex.Match(args, @"\{(\d+)\}$").Groups[1].Value);
                    await writer.WriteLineAsync("+ go ahead");
                    await reader.ReadBlockAsync(new char[size]);
                    await reader.ReadLineAsync();
                    ok = $"[APPENDUID 1 {Appended.Count}] done";
                    break;
                case "UID" when args.StartsWith("COPY", StringComparison.Ordinal):
                    Copied.Add(args.Split(' ', 3)[2].Trim('"'));
                    break;
                case "UID" when args.StartsWith("SEARCH", StringComparison.Ordinal):
                    await writer.WriteLineAsync("* SEARCH");
                    break;
            }
            await writer.WriteLineAsync($"{tag} OK {ok}");
        }
    }

    /// <summary>Whether a LIST with these arguments (<c>"" pattern</c>, or with SPECIAL-USE) returns the folder.</summary>
    private static bool Lists(string args, (string Name, string Attributes) folder)
    {
        if (args.StartsWith("(SPECIAL-USE)", StringComparison.Ordinal) && !Regex.IsMatch(folder.Attributes, @"\\(Drafts|Sent|Trash|Junk)"))
            return false;
        var pattern = Regex.Escape(args[(args.LastIndexOf(' ') + 1)..].Trim('"'))
            .Replace("%", "[^.]*").Replace("\\*", ".*");
        return Regex.IsMatch(folder.Name, $"^{pattern}$");
    }
}
