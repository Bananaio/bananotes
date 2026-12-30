using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BanaNotes.Agent;

/// <summary>
/// The Model Context Protocol over standard input and output: one JSON message on each line.
/// Speaks 2026-07-28, where every request stands alone, and the versions before it, which begin with a handshake.
/// https://modelcontextprotocol.io/specification/2026-07-28
/// </summary>
internal sealed class Mcp(Func<AgentRequest, AgentAnswer> ask)
{
    private const string Modern = "2026-07-28", Meta = "io.modelcontextprotocol/";
    private static readonly string[] Older = ["2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];
    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private bool _greeted;

    private sealed class Wrong(int code, string message, JsonObject? data = null) : Exception(message) { public int Code => code; public JsonObject? More => data; }

    public void Run(Stream input, Stream output)
    {
        using var lines = new StreamReader(input, new UTF8Encoding(false));
        while (lines.ReadLine() is { } line)
        {
            if (line.Trim() == "" || Answer(line) is not { } answer) continue;
            output.Write(Encoding.UTF8.GetBytes(answer + "\n")); output.Flush();
        }
    }

    /// <summary>The answer to one message, or null if it doesn't want one.</summary>
    internal string? Answer(string line)
    {
        JsonNode? id = null;
        JsonObject Say(string what, JsonNode? value) => new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), [what] = value };
        JsonObject Error(int code, string message, JsonObject? data = null) { var e = new JsonObject { ["code"] = code, ["message"] = message }; if (data != null) e["data"] = data; return Say("error", e); }
        JsonObject? answer;
        try
        {
            using var doc = JsonDocument.Parse(line); var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("method", out var method) || method.ValueKind != JsonValueKind.String) return Error(-32600, "This isn't a request.").ToJsonString(Plain);
            if (!m.TryGetProperty("id", out var i)) return null;
            if (i.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return Error(-32600, "The id has to be text or a number.").ToJsonString(Plain);
            id = JsonNode.Parse(i.GetRawText());
            JsonElement? p = m.TryGetProperty("params", out var x) && x.ValueKind == JsonValueKind.Object ? x : null;
            answer = Say("result", Handle(method.GetString()!, p));
        }
        catch (JsonException) { answer = Error(-32700, "This isn't JSON."); }
        catch (Wrong w) { answer = Error(w.Code, w.Message, w.More); }
        // One bad request must not end the connection.
        catch (Exception e) { answer = Error(-32603, "It didn't work. " + e.Message); }
        return answer.ToJsonString(Plain);
    }

    private static JsonObject Me => new() { ["name"] = "bananotes", ["title"] = "BanaNotes", ["version"] = typeof(Mcp).Assembly.GetName().Version!.ToString(3) };

    private JsonObject Handle(string method, JsonElement? p)
    {
        if (method == "initialize")
        {
            _greeted = true; var wanted = p?.TryGetProperty("protocolVersion", out var v) == true && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return new() { ["protocolVersion"] = Older.Contains(wanted) ? wanted : Older[0], ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = Me, ["instructions"] = Tools.Instructions };
        }
        JsonElement meta = p is { } all && all.TryGetProperty("_meta", out var given) && given.ValueKind == JsonValueKind.Object ? given : default, version = default;
        bool modern = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty(Meta + "protocolVersion", out version);
        if (modern)
        {
            if (version.ValueKind != JsonValueKind.String) throw new Wrong(-32602, "protocolVersion has to be text.");
            if (version.GetString() != Modern) throw new Wrong(-32022, "Unsupported protocol version", new() { ["supported"] = new JsonArray(Modern), ["requested"] = version.GetString() });
            if (!meta.TryGetProperty(Meta + "clientCapabilities", out var can) || can.ValueKind != JsonValueKind.Object) throw new Wrong(-32602, $"_meta needs {Meta}clientCapabilities.");
        }
        else if (method == "ping") return [];
        else if (!_greeted) throw new Wrong(-32602, $"Every request needs _meta with {Meta}protocolVersion ({Modern}), or begin with initialize for the versions {string.Join(", ", Older)}.");

        var result = method switch
        {
            "server/discover" when modern => new JsonObject { ["supportedVersions"] = new JsonArray(Modern), ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["instructions"] = Tools.Instructions },
            "tools/list" => new JsonObject { ["tools"] = Tools.List() },
            "tools/call" => Call(p),
            _ => throw new Wrong(-32601, $"There is no method {method}.")
        };
        if (modern)
        {
            result["resultType"] = "complete"; result["_meta"] = new JsonObject { [Meta + "serverInfo"] = Me };
            if (method != "tools/call") { result["ttlMs"] = 3_600_000; result["cacheScope"] = "public"; }
        }
        return result;
    }

    private JsonObject Call(JsonElement? p)
    {
        var name = p?.TryGetProperty("name", out var n) == true && n.ValueKind == JsonValueKind.String ? n.GetString()! : throw new Wrong(-32602, "The name of the tool is missing.");
        var (request, wrong) = Tools.Request(name, p?.TryGetProperty("arguments", out var a) == true ? a : null) ?? throw new Wrong(-32602, $"There is no tool {name}.");
        var answer = wrong != null ? new AgentAnswer { Text = wrong, Failed = true } : ask(request!);
        var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = answer.Text });
        if (answer.Png != null) content.Add((JsonNode)new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(answer.Png), ["mimeType"] = "image/png" });
        return new() { ["content"] = content, ["isError"] = answer.Failed };
    }
}
