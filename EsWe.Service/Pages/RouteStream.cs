using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;

namespace EsWe.Service;

// React Router 8 uses turbo-stream v2: one line containing a table of values.
// Object keys "_n" and array elements reference table positions, not inline values.
internal sealed class RouteStream : IResult
{
    private const int Null = -5;
    private const int Undefined = -7;
    private readonly Dictionary<string, int> routes = [];
    private readonly Dictionary<object, int> references = [];
    private readonly List<object> values;
    private int status = StatusCodes.Status200OK;

    internal RouteStream() => values = [routes];

    internal void Data(string route, IEnumerable<KeyValuePair<string, JsonNode?>> data) =>
        routes[Key(route)] = Add(new Dictionary<string, int> { [Key("data")] = Add(Fields(data, loader: true)) });

    internal void Error(string route, int code)
    {
        status = code;
        // Collections throw data(null, { status }); other loaders throw a plain text Response.
        var collection = route == "routes/library-collections";
        var body = collection ? Null : StringRef(ReasonPhrases.GetReasonPhrase(code));
        var text = StringRef(collection ? "Internal Server Error" : "");
        var error = Add(new object[] { "ErrorResponse", body, Add(code), text });
        routes[Key(route)] = Add(new Dictionary<string, int> { [Key("error")] = error });
    }

    internal void Redirect(string location)
    {
        status = StatusCodes.Status202Accepted;
        var redirect = new JsonObject
        {
            ["redirect"] = location,
            ["status"] = 302,
            ["revalidate"] = false,
            ["reload"] = false,
            ["replace"] = false
        };
        values[0] = new object[] { "SingleFetchRedirect", Reference(redirect) };
    }

    private int Add(object value)
    {
        values.Add(value);
        return values.Count - 1;
    }

    private string Key(string name) => "_" + StringRef(name).ToString(CultureInfo.InvariantCulture);

    private int StringRef(string value) => references.TryGetValue(value, out var index)
        ? index : references[value] = Add(value);

    private Dictionary<string, int> Fields(IEnumerable<KeyValuePair<string, JsonNode?>> fields, bool loader = false)
    {
        var result = new Dictionary<string, int>();
        foreach (var (name, value) in fields)
        {
            var key = Key(name);
            if (loader && value is null && name is "cookieConsentStatus" or "currentUser" or "mountedLibrary" or
                "preference" or "state" or "core" or "error")
                result[key] = Undefined;
            else if (name is "createdAt" or "updatedAt" or "gameReleaseDate" or "lastLaunched" &&
                value is JsonValue date && date.Parent is JsonObject row && row.ContainsKey("fileId") &&
                date.TryGetValue<string>(out var iso) && DateTimeOffset.TryParseExact(iso, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
                result[key] = Add(new object[] { "D", timestamp.ToUnixTimeMilliseconds() });
            else
                result[key] = Reference(value);
        }
        return result;
    }

    private int Reference(JsonNode? node)
    {
        if (node is null)
            return Null;
        if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text))
            return StringRef(text);
        if (references.TryGetValue(node, out var index))
            return index;
        return references[node] = node switch
        {
            JsonObject map => Add(Fields(map)),
            JsonArray list => Add(list.Select(Reference).ToArray()),
            _ => Add(node)
        };
    }

    public async Task ExecuteAsync(HttpContext c)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "text/x-script";
        c.Response.Headers["X-Remix-Response"] = "yes";
        if (HttpMethods.IsHead(c.Request.Method))
            return;
        await JsonSerializer.SerializeAsync(c.Response.Body, values, cancellationToken: c.RequestAborted);
        await c.Response.WriteAsync("\n", c.RequestAborted);
    }
}
