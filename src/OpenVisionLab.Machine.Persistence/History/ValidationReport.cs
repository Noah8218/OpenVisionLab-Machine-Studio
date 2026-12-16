using System.Net;
using System.Text;

namespace OpenVisionLab.Machine.Persistence.History;

/// <summary>One local, self-contained report. Label and value text is untrusted, including recipe names.</summary>
public sealed record ValidationReport(string Title, string Limits, string[] Headers, string[][] Measurements,
    IReadOnlyList<(string Title, string[] Lines)> Sections)
{
    public async Task SaveAsync(string path, CancellationToken token)
    {
        if (!string.Equals(Path.GetExtension(path), ".html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(nameof(path));
        var fullPath = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(fullPath)!, Path.GetRandomFileName());
        var html = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">");
        string Encode(string value) => WebUtility.HtmlEncode(value);
        html.Append($"<title>{Encode(Title)}</title><style>body{{max-width:1080px;margin:4% auto;padding:0 16px;font:15px/1.6 'Segoe UI',sans-serif;overflow-wrap:anywhere}}table{{width:100%;border-collapse:collapse}}th,td{{border-bottom:1px solid;padding:8px;text-align:left}}tr{{break-inside:avoid}}</style></head>");
        html.Append($"<body><h1>{Encode(Title)}</h1><p>{Encode(Limits)}</p><table><thead><tr>");
        foreach (var header in Headers) html.Append($"<th>{Encode(header)}</th>");
        html.Append("</tr></thead><tbody>");
        foreach (var row in Measurements)
        {
            html.Append("<tr>");
            foreach (var cell in row) html.Append($"<td>{Encode(cell)}</td>");
            html.Append("</tr>");
        }
        html.Append("</tbody></table>");
        foreach (var section in Sections.Where(section => section.Lines.Length > 0))
        {
            html.Append($"<h2>{Encode(section.Title)}</h2><ul>");
            foreach (var line in section.Lines) html.Append($"<li>{Encode(line)}</li>");
            html.Append("</ul>");
        }
        html.Append("</body></html>");
        try
        {
            await File.WriteAllTextAsync(temp, html.ToString(), Encoding.UTF8, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, fullPath, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
