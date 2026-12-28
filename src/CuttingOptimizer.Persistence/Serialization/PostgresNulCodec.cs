using System.Text;

namespace CuttingOptimizer.Persistence.Serialization;

/// <summary>
/// Lossless reversible text encoder preventing raw NUL (U+0000) characters from entering PostgreSQL text or JSONB storage.
/// Escapes <c>\</c> as <c>\\</c> and <c>\0</c> as <c>\0</c>.
/// </summary>
public static class PostgresNulCodec
{
    public static string Encode(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (value.IndexOfAny(['\\', '\0']) < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length + 4);
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                builder.Append("\\\\");
            }
            else if (ch == '\0')
            {
                builder.Append("\\0");
            }
            else
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    public static string Decode(string encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);

        if (encoded.IndexOf('\\') < 0)
        {
            return encoded;
        }

        var builder = new StringBuilder(encoded.Length);
        for (var i = 0; i < encoded.Length; i++)
        {
            var ch = encoded[i];
            if (ch != '\\')
            {
                builder.Append(ch);
                continue;
            }

            if (i + 1 >= encoded.Length)
            {
                throw new InvalidOperationException("Encoded PostgreSQL text ends with an incomplete escape sequence.");
            }

            var next = encoded[++i];
            if (next == '\\')
            {
                builder.Append('\\');
            }
            else if (next == '0')
            {
                builder.Append('\0');
            }
            else
            {
                throw new InvalidOperationException($"Encoded PostgreSQL text contains unsupported escape sequence '\\{next}'.");
            }
        }

        return builder.ToString();
    }
}
