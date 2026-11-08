using System.Net;

namespace Xxsm.Core.GameBanana;

public sealed partial class GameBananaClient
{

    private GameBananaDownloadBlockedException Blocked(HttpResponseMessage response, Uri address, long? modId)
    {
        LogRefusal(response, address, body: null);

        return new GameBananaDownloadBlockedException(
            "GameBanana wants a browser to fetch this one — it answered with a web page instead of " +
            "the archive. Everything it told XXSM about the mod has been kept: open the page, " +
            "download the file yourself, and drop it in.",
            modId is { } id ? new Uri(GameBananaUrl.ForMod(id)) : address,
            modId);
    }

    /// <summary>Why an answer that should have been the mod's details was not, in words.</summary>
    private GameBananaException NotData(HttpResponseMessage response, string? body, Uri address, long? modId)
    {
        LogRefusal(response, address, body);

        if (IsChallenge(response))
        {
            return new GameBananaException(
                "GameBanana is asking for a browser check before it will answer — protection the " +
                "site puts in front of everyone, not a limit on XXSM. Mod management is unaffected; " +
                "try the look-up again in a few minutes.",
                modId,
                address);
        }

        if (body is not null && StartsWithMarkup(body.AsSpan()))
        {
            return new GameBananaException(
                "gamebanana.com answered with a web page" +
                (TitleOf(body) is { } title ? $" (\"{title}\")" : string.Empty) +
                " instead of the mod's details. Mod management is unaffected; try the look-up again " +
                "in a few minutes.",
                modId,
                address);
        }

        return new GameBananaException(
            $"gamebanana.com answered with {response.Content.Headers.ContentType?.MediaType ?? "something"} " +
            "that is not the mod's details. Mod management is unaffected; try the look-up again in a few minutes.",
            modId,
            address);
    }

    /// <summary>Logs everything that tells a challenge from a mislabelled answer.</summary>
    private void LogRefusal(HttpResponseMessage response, Uri address, string? body) =>
        _logger.Warning(
            "GameBanana answered {Address} with {Status} {MediaType} (cache {CacheStatus}, " +
            "challenge {Challenge}, page title {Title}), which is not what was asked for",
            address,
            (int)response.StatusCode,
            response.Content.Headers.ContentType?.MediaType ?? "(no type)",
            HeaderOf(response, "cf-cache-status") ?? "(none)",
            HeaderOf(response, "cf-mitigated") ?? "(none)",
            body is null ? "(not read)" : TitleOf(body) ?? "(none)");

    /// <summary>Whether Cloudflare, in front of the site, says this is a browser challenge.</summary>
    private static bool IsChallenge(HttpResponseMessage response) =>
        string.Equals(HeaderOf(response, "cf-mitigated"), "challenge", StringComparison.OrdinalIgnoreCase);

    private static string? HeaderOf(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

    /// <summary>Whether a body is JSON by its first character, whatever it was labelled.</summary>
    private static bool LooksLikeData(string body)
    {
        var start = body.AsSpan().TrimStart().TrimStart('\uFEFF');

        return start.Length > 0 && start[0] is '{' or '[';
    }

    private static bool StartsWithMarkup(ReadOnlySpan<char> text)
    {
        var start = text.TrimStart().TrimStart('\uFEFF');

        return start.Length > 0 && start[0] == '<';
    }

    private static bool StartsWithMarkup(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith("\uFEFF"u8))
        {
            bytes = bytes[3..];
        }

        var start = bytes.TrimStart(" \t\r\n"u8);

        return start.Length > 0 && start[0] == (byte)'<';
    }

    private static string? TitleOf(string body)
    {
        var open = body.IndexOf("<title", StringComparison.OrdinalIgnoreCase);

        var from = open < 0 ? -1 : body.IndexOf('>', open);

        if (from < 0)
        {
            return null;
        }

        var close = body.IndexOf("</title", from, StringComparison.OrdinalIgnoreCase);

        if (close < 0)
        {
            return null;
        }

        var title = System.Net.WebUtility.HtmlDecode(body[(from + 1)..close]).Trim();

        return title.Length is > 0 and <= 120 ? title : null;
    }

    private static GameBananaException Refused(
        HttpStatusCode status, string? reason, Uri address, long? modId, int attempts) => status switch
        {
            HttpStatusCode.NotFound => new GameBananaException(
                modId is { } id
                    ? $"There is no mod {id.ToString(CultureInfo.InvariantCulture)} on GameBanana — check the address."
                    : $"GameBanana has nothing at '{address}'.",
                modId,
                address),
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new GameBananaException(
                $"GameBanana refused the request ({(int)status} {reason}). That mod may be private or withheld.",
                modId,
                address),
            _ => new GameBananaException(
                $"GameBanana answered {(int)status} {reason} after " +
                $"{attempts.ToString(CultureInfo.InvariantCulture)} attempt(s). Mod management is " +
                "unaffected; try again later.",
                modId,
                address),
        };

    private static T? Deserialise<T>(string body, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, long modId)
    {
        try
        {
            return JsonSerializer.Deserialize(body, type);
        }
        catch (JsonException ex)
        {
            throw new GameBananaException(
                $"GameBanana's answer for mod {modId.ToString(CultureInfo.InvariantCulture)} was not " +
                $"readable: {ex.Message}",
                modId,
                innerException: ex);
        }
    }
}
