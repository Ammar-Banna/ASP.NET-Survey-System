using System.Text;

namespace SurveySystem.Web.Features.Admin;

/// <summary>RFC 4180 CSV with spreadsheet formula-injection protection.</summary>
public static class Csv
{
    public static string Field(string? value)
    {
        value ??= "";
        // Cells starting with = + - @ (or tab/CR) are evaluated as formulas by Excel/Sheets: neutralise with a leading quote.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        var needsQuotes = value.AsSpan().IndexOfAny(",\"\r\n;") >= 0 || value.StartsWith('\'');
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    public static string Line(params string?[] fields) => string.Join(',', fields.Select(Field)) + "\r\n";

    /// <summary>UTF-8 with BOM so Excel opens Arabic text correctly.</summary>
    public static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: true);
}
