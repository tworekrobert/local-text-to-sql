using System.Globalization;
using System.Text;

namespace TextToSql;

/// <summary>Rows as plain aligned text, for the terminal and for MCP replies.</summary>
public static class TextTable
{
    private const int MaxWidth = 40;

    public static string Format(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows)
    {
        var cells = rows.Select(r => r.Select(Show).ToArray()).ToList();
        var widths = columns.Select((c, i) => Math.Min(MaxWidth, cells.Select(r => r[i].Length).Prepend(c.Length).Max())).ToArray();

        // Plain \n on every system: the text also travels inside MCP replies, where \r\n shows up doubled.
        var text = new StringBuilder();
        text.Append(Line(columns.ToArray(), widths)).Append('\n');
        text.Append(string.Join("  ", widths.Select(w => new string('-', w)))).Append('\n');
        foreach (var row in cells)
        {
            text.Append(Line(row, widths)).Append('\n');
        }
        return text.ToString();
    }

    private static string Line(string[] values, int[] widths) =>
        string.Join("  ", values.Select((v, i) => Fit(v, widths[i]).PadRight(widths[i]))).TrimEnd();

    private static string Fit(string value, int width) => value.Length <= width ? value : value[..(width - 1)] + "~";

    private static string Show(object? value) => value switch
    {
        null => "NULL",
        double d => d.ToString("0.######", CultureInfo.InvariantCulture),
        byte[] bytes => $"<{bytes.Length} bytes>",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!.ReplaceLineEndings(" "),
    };
}
