using System.Text.RegularExpressions;

namespace SharpFAI.Editor.Presentation;

/// <summary>Reads the Markdown subset used by docs/user-guide.md once, when first opened.</summary>
internal static class UserGuide
{
    internal abstract record Block;
    internal sealed record Paragraph(string Text, bool Heading = false) : Block;
    internal sealed record Code(string Text) : Block;
    internal sealed record Table(string[] Header, string[][] Rows) : Block;
    internal sealed record Link(string Label, string Url);
    internal sealed record Chapter(string Title, Block[] Blocks, Link[] Links);

    internal static readonly Chapter[] Chapters = Read();

    internal static Chapter[] Search(string query)
    {
        query = query.Trim();
        if (query.Length == 0) return Chapters;
        bool Match(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
        List<Chapter> results = [];
        foreach (var chapter in Chapters)
        {
            if (Match(chapter.Title))
            {
                results.Add(chapter);
                continue;
            }

            List<Block> blocks = [];
            Paragraph? heading = null;
            bool wholeSection = false;
            foreach (var block in chapter.Blocks)
            {
                if (block is Paragraph { Heading: true } title)
                {
                    heading = title;
                    wholeSection = Match(title.Text);
                    continue;
                }
                var hit = wholeSection ? block : block switch
                {
                    Paragraph p when Match(p.Text) => p,
                    Code code when Match(code.Text) => code,
                    Table t when t.Header.Any(Match) => t,
                    Table t => t with { Rows = t.Rows.Where(row => row.Any(Match)).ToArray() },
                    _ => null
                };
                if (hit is null or Table { Rows.Length: 0 }) continue;
                if (heading is not null) blocks.Add(heading);
                heading = null;
                blocks.Add(hit);
            }
            if (blocks.Count > 0) results.Add(chapter with { Blocks = blocks.ToArray() });
        }
        return results.ToArray();
    }

    private static Chapter[] Read()
    {
        using var stream = typeof(UserGuide).Assembly.GetManifestResourceStream("SharpFAI.Editor.UserGuide.md")
            ?? throw new InvalidOperationException("Missing embedded user guide.");
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n');
        List<Chapter> chapters = [];
        List<Block> blocks = [];
        List<Link> links = [];
        string? title = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("# ") || line.StartsWith("- [") && line.Contains("](#"))
                continue;
            if (line.StartsWith("## "))
            {
                // Keep the introductory paragraph on the first page and generate navigation from headings.
                if (title is not null) FinishChapter();
                title = line[3..];
            }
            else if (line.StartsWith("```"))
            {
                int start = ++i;
                while (i < lines.Length && !lines[i].StartsWith("```")) i++;
                blocks.Add(new Code(string.Join("\n", lines, start, i - start)));
            }
            else if (line.StartsWith('|') && i + 1 < lines.Length && lines[i + 1].StartsWith("| ---"))
            {
                var header = Cells(line);
                i++;
                List<string[]> rows = [];
                while (i + 1 < lines.Length && lines[i + 1].StartsWith('|')) rows.Add(Cells(lines[++i]));
                blocks.Add(new Table(header, rows.ToArray()));
            }
            else if (line.StartsWith("### ")) blocks.Add(new Paragraph(Plain(line[4..]), Heading: true));
            else blocks.Add(new Paragraph(Plain(line.StartsWith("- ") ? "• " + line[2..] : line)));
        }
        FinishChapter();
        return chapters.ToArray();

        void FinishChapter()
        {
            chapters.Add(new Chapter(title!, blocks.ToArray(), links.Distinct().ToArray()));
            blocks.Clear();
            links.Clear();
        }

        string[] Cells(string row) => row.Trim().Trim('|').Split('|', StringSplitOptions.TrimEntries)
            .Select(Plain).ToArray();

        string Plain(string text) => Regex.Replace(text.Replace("**", "").Replace("`", ""),
            @"\[([^\]]+)\]\(([^)]+)\)", match =>
            {
                string label = match.Groups[1].Value;
                string url = match.Groups[2].Value;
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    url = "https://github.com/adofaiex/SharpFAI.Editor/blob/main/docs/" + url;
                links.Add(new(label, url));
                return label;
            });
    }
}
