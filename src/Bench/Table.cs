using System.Globalization;

namespace Bench;

/// <summary>Rows as plain aligned text for the terminal.</summary>
public static class Table
{
    private const int MaxWidth = 40;

    public static void Print(IReadOnlyList<string> columns, IReadOnlyList<object?[]> rows)
    {
        var cells = rows.Select(r => r.Select(Show).ToArray()).ToList();
        var widths = columns.Select((c, i) => Math.Min(MaxWidth, cells.Select(r => r[i].Length).Prepend(c.Length).Max())).ToArray();

        Console.WriteLine(Line(columns.ToArray(), widths));
        Console.WriteLine(string.Join("  ", widths.Select(w => new string('-', w))));
        foreach (var row in cells)
        {
            Console.WriteLine(Line(row, widths));
        }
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
