using System.Text.RegularExpressions;

namespace TextToSql;

/// <summary>Pulls the one SQL query out of a model reply.</summary>
public static partial class SqlExtractor
{
    public static string? Extract(string reply)
    {
        var text = StripThinking(reply);

        var fences = Fence().Matches(text);
        var tagged = fences.FirstOrDefault(m => m.Groups["lang"].Value.Trim().ToLowerInvariant() is "sql" or "sqlite");
        var chosen = tagged ?? fences.FirstOrDefault();
        if (chosen is not null)
        {
            return Clean(chosen.Groups["body"].Value);
        }

        // No fence: accept the reply only if it is nothing but a query.
        var bare = text.Trim();
        return StartsLikeQuery().IsMatch(bare) ? Clean(bare) : null;
    }

    private static string StripThinking(string reply)
    {
        var closed = reply.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        return closed >= 0 ? reply[(closed + "</think>".Length)..] : reply;
    }

    private static string? Clean(string sql)
    {
        var trimmed = sql.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    [GeneratedRegex(@"```(?<lang>[^\n`]*)\n(?<body>.*?)```", RegexOptions.Singleline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"^(SELECT|WITH)\b", RegexOptions.IgnoreCase)]
    private static partial Regex StartsLikeQuery();
}
