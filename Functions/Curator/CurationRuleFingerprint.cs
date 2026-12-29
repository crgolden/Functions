namespace Functions.Curator;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

public static class CurationRuleFingerprint
{
    private const char FirstLiteralCharacter = ' ';
    private const char FirstEscapedHighCharacter = '\u007f';
    private const int EnclosingQuoteCount = 2;
    private const string EscapedBackslash = "\\\\";
    private const string EscapedQuote = "\\\"";
    private const string EscapedBackspace = "\\b";
    private const string EscapedFormFeed = "\\f";
    private const string EscapedLineFeed = "\\n";
    private const string EscapedCarriageReturn = "\\r";
    private const string EscapedTab = "\\t";
    private const string UnicodeEscapeFormat = "\\u{0:x4}";
    private const string ItemSeparator = ", ";

    public static string PythonJsonNumber(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string PythonJsonString(string value)
    {
        var builder = new StringBuilder(value.Length + EnclosingQuoteCount);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\':
                    builder.Append(EscapedBackslash);
                    break;
                case '"':
                    builder.Append(EscapedQuote);
                    break;
                case '\b':
                    builder.Append(EscapedBackspace);
                    break;
                case '\f':
                    builder.Append(EscapedFormFeed);
                    break;
                case '\n':
                    builder.Append(EscapedLineFeed);
                    break;
                case '\r':
                    builder.Append(EscapedCarriageReturn);
                    break;
                case '\t':
                    builder.Append(EscapedTab);
                    break;
                default:
                    if (character >= FirstLiteralCharacter && character < FirstEscapedHighCharacter)
                    {
                        builder.Append(character);
                    }
                    else
                    {
                        builder.AppendFormat(CultureInfo.InvariantCulture, UnicodeEscapeFormat, (int)character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    public static string Compute(IReadOnlyList<IReadOnlyList<string>> canonicalRows)
    {
        var builder = new StringBuilder().Append('[');
        for (var row = 0; row < canonicalRows.Count; row++)
        {
            if (row > 0)
            {
                builder.Append(ItemSeparator);
            }

            builder.Append('[').Append(string.Join(ItemSeparator, canonicalRows[row])).Append(']');
        }

        builder.Append(']');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }
}
