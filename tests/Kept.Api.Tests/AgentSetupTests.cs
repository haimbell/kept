using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kept.Api.Agents;

namespace Kept.Api.Tests;

/// <summary>
/// Connect Claude Code: the command a person pastes carries only a one-time setup code; running it creates a write token
/// and a script that saves it with the server's address, connects the MCP server and installs the plugin.
/// </summary>
public sealed class AgentSetupTests(KeptApiFactory factory) : IClassFixture<KeptApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> CommandAsync(HttpClient client)
    {
        var response = await client.PostAsync("/api/mcp/agent-setup", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("command").GetString()!;
    }

    /// <summary>What the command's curl does: POST the setup link and get the script back.</summary>
    private async Task<string> ExchangeAsync(string command)
    {
        var url = command.Split(' ').Single(p => p.StartsWith("http", StringComparison.Ordinal));
        using var anonymous = factory.CreateClient();
        var response = await anonymous.PostAsync(new Uri(url).PathAndQuery, null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static string TokenIn(string script) =>
        script.Split('\n').Single(l => l.StartsWith("kept_token=", StringComparison.Ordinal))["kept_token=".Length..].Trim('\'');

    [Fact]
    public async Task The_command_holds_no_token_and_works_once()
    {
        var (member, _) = await factory.MemberAsync("agent.setup@example.com");
        var command = await CommandAsync(member);
        Assert.Matches(@"^curl -fsSL -X POST http://localhost/api/agent-setup/kept_setup_\S+ \| sh$", command);
        Assert.DoesNotContain("kept_pat_", command);

        var script = await ExchangeAsync(command);
        Assert.Contains("kept_url='http://localhost'", script);
        var token = TokenIn(script);
        Assert.StartsWith("kept_pat_", token);

        // A token that writes tasks, listed with the person's tokens so they can revoke it.
        var listed = Assert.Single((await member.GetFromJsonAsync<JsonElement>("/api/mcp/tokens", Ct)).EnumerateArray());
        Assert.Equal(AgentSetupModule.TokenName, listed.GetProperty("name").GetString());
        Assert.Equal(["plan:read", "tasks:write"], listed.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
        await using var mcp = await factory.McpAsync(token);
        var (_, error) = await mcp.CallAsync("add_task", new { title = "Set up by the one-paste command", why = "Checks the token writes.", effort_minutes = 10 });
        Assert.False(error);

        // The same command again does nothing but say so.
        var again = await ExchangeAsync(command);
        Assert.Contains("expired or was already used", again);
        Assert.Contains("exit 1", again);
        Assert.DoesNotContain("kept_pat_", again);
        Assert.Single((await member.GetFromJsonAsync<JsonElement>("/api/mcp/tokens", Ct)).EnumerateArray());
    }

    [Fact]
    public async Task A_made_up_code_gets_nothing_and_only_a_signed_in_person_gets_a_command()
    {
        var script = await ExchangeAsync("curl -fsSL -X POST http://localhost/api/agent-setup/kept_setup_made-up | sh");
        Assert.Contains("expired or was already used", script);
        Assert.DoesNotContain("kept_pat_", script);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/mcp/agent-setup", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_script_saves_the_token_and_address_and_sets_up_claude_code()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var home = Directory.CreateTempSubdirectory("kept-setup-home").FullName;
        var bin = Directory.CreateTempSubdirectory("kept-setup-bin").FullName;
        try
        {
            // A stand-in claude that logs what it was asked to do.
            var claude = Path.Combine(bin, "claude");
            await File.WriteAllTextAsync(claude, "#!/bin/sh\necho \"$*\" >> \"$HOME/claude.log\"\n", Ct);
            File.SetUnixFileMode(claude, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var script = AgentSetupModule.Setup("https://kept.example.com", "kept_pat_abc");
            var run = new ProcessStartInfo("/bin/sh") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            run.Environment["HOME"] = home;
            run.Environment["PATH"] = bin + ":/usr/bin:/bin";
            using var sh = Process.Start(run)!;
            await sh.StandardInput.WriteAsync(script);
            sh.StandardInput.Close();
            var output = await sh.StandardOutput.ReadToEndAsync(Ct);
            await sh.WaitForExitAsync(Ct);
            Assert.True(sh.ExitCode == 0, output + await sh.StandardError.ReadToEndAsync(Ct));

            var tokenFile = Path.Combine(home, ".config/kept/agent-token");
            Assert.Equal("kept_pat_abc\n", await File.ReadAllTextAsync(tokenFile, Ct));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(tokenFile));
            Assert.Equal("https://kept.example.com\n", await File.ReadAllTextAsync(Path.Combine(home, ".config/kept/url"), Ct));
            Assert.Equal(
                [
                    "mcp add --scope user --transport http kept https://kept.example.com/mcp --header Authorization: Bearer kept_pat_abc",
                    "plugin marketplace add haimbell/kept",
                    "plugin install kept-agent@kept",
                ],
                (await File.ReadAllLinesAsync(Path.Combine(home, "claude.log"), Ct)));
            Assert.Contains("installed the kept-agent plugin", output);
        }
        finally
        {
            Directory.Delete(home, true);
            Directory.Delete(bin, true);
        }
    }
}
