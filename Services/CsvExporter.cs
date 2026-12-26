using System.Globalization;
using System.Text;
using EventRegistration.Models;

namespace EventRegistration.Services;

public static class CsvExporter
{
    public static string Export(IEnumerable<Registration> registrations, SiteOptions site)
    {
        var sb = new StringBuilder();
        AppendRow(sb, "Id", "Name", "Email", "Phone", "College", "Department", "Year", $"Registered at ({site.TimeZoneId})");
        foreach (var r in registrations)
        {
            AppendRow(sb,
                r.Id.ToString(CultureInfo.InvariantCulture),
                r.Name, r.Email, r.PhoneNumber, r.College, r.Department,
                r.Year.ToString(CultureInfo.InvariantCulture),
                site.ToLocal(r.CreatedAt).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static void AppendRow(StringBuilder sb, params string[] cells)
    {
        sb.Append(string.Join(",", cells.Select(Cell)));
        sb.Append("\r\n");
    }

    /// <summary>
    /// Quotes a cell and defuses spreadsheet formulas: a cell starting with = + - @
    /// (or a tab or carriage return) gets a leading single quote.
    /// </summary>
    public static string Cell(string? value)
    {
        value ??= string.Empty;
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
