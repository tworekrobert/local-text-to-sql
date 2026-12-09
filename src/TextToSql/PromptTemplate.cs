using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TextToSql;

/// <summary>A prompt file from the prompts folder, compiled into the library. {{name}} marks a gap.</summary>
public sealed partial class PromptTemplate
{
    private readonly string text;
    private readonly HashSet<string> gaps;

    public PromptTemplate(string name, string text)
    {
        Name = name;
        // A Windows checkout can turn the prompt files' \n into \r\n. The model would then see other
        // bytes and the hash would stop matching the committed run files, so both use \n.
        this.text = text = text.ReplaceLineEndings("\n");
        gaps = Gap().Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
    }

    /// <summary>File name without .md, e.g. "r0.v1".</summary>
    public string Name { get; }

    /// <summary>Changes whenever the file's text changes, even if the version in the name did not.</summary>
    public string Hash { get; }

    /// <summary>One hash for the set of prompts a rung uses; a single prompt keeps its own hash.</summary>
    public static string CombinedHash(IReadOnlyList<PromptTemplate> prompts) =>
        prompts.Count == 1
            ? prompts[0].Hash
            : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|", prompts.Select(p => p.Hash)))))[..12];

    public static PromptTemplate Load(string name)
    {
        using var stream = typeof(PromptTemplate).Assembly.GetManifestResourceStream($"prompts.{name}.md")
            ?? throw new InvalidOperationException($"Prompt file {name}.md is missing from the build.");
        using var reader = new StreamReader(stream);
        return new PromptTemplate(name, reader.ReadToEnd());
    }

    public string Fill(IReadOnlyDictionary<string, string> values)
    {
        var missing = gaps.Where(g => !values.ContainsKey(g)).ToList();
        var extra = values.Keys.Where(k => !gaps.Contains(k)).ToList();
        if (missing.Count > 0 || extra.Count > 0)
        {
            throw new ArgumentException(
                $"Prompt {Name}: missing [{string.Join(", ", missing)}], not in the file [{string.Join(", ", extra)}].");
        }
        // One pass, so a value that happens to contain {{...}} is never filled again.
        return Gap().Replace(text, m => values[m.Groups[1].Value]);
    }

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Gap();
}
