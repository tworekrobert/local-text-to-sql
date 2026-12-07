using System.Text;

namespace TextToSql;

/// <summary>
/// BIRD's execution accuracy: a prediction is right when set(predicted rows) == set(reference rows),
/// compared the way Python compares the tuples sqlite3 returns. Row order and duplicates are ignored,
/// and 1 equals 1.0, but 1 does not equal "1".
/// </summary>
public static class ExecutionMatch
{
    public static bool SameRows(IEnumerable<object?[]> predicted, IEnumerable<object?[]> reference)
    {
        var a = predicted.Select(RowKey).ToHashSet(StringComparer.Ordinal);
        var b = reference.Select(RowKey).ToHashSet(StringComparer.Ordinal);
        return a.SetEquals(b);
    }

    /// <summary>One string per distinct result, so results can be grouped the way the scorer compares them.</summary>
    public static string ResultKey(IEnumerable<object?[]> rows) =>
        string.Join("\n", rows.Select(RowKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    internal static string RowKey(object?[] row)
    {
        var key = new StringBuilder();
        key.Append(row.Length).Append('|');
        foreach (var value in row)
        {
            AppendValue(key, value);
        }
        return key.ToString();
    }

    private static void AppendValue(StringBuilder key, object? value)
    {
        switch (value)
        {
            case null or DBNull:
                key.Append('n');
                break;
            case long l:
                key.Append('i').Append(l).Append(';');
                break;
            case int i:
                key.Append('i').Append(i).Append(';');
                break;
            case double d when IsWholeLong(d):
                // Python: 3.0 == 3 and hash(3.0) == hash(3), so both land in the same set slot.
                key.Append('i').Append((long)d).Append(';');
                break;
            case double d:
                key.Append('f').Append(BitConverter.DoubleToInt64Bits(d)).Append(';');
                break;
            case string s:
                key.Append('s').Append(s.Length).Append(':').Append(s);
                break;
            case byte[] bytes:
                key.Append('b').Append(Convert.ToHexString(bytes)).Append(';');
                break;
            default:
                throw new ArgumentException($"Unexpected SQLite value type {value.GetType().Name}.");
        }
    }

    // Every whole double in [-2^63, 2^63) converts to long exactly.
    private static bool IsWholeLong(double d) =>
        d == Math.Floor(d) && d >= -9.2233720368547758E18 && d < 9.2233720368547758E18;
}
