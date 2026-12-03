using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Qiqqa.Documents.PDF.MetadataSuggestions
{
    // Pure rules shared by the WPF application and the offline regression tests.
    internal static class ResearchAutomationRules
    {
        internal static string NormalizeTitle(string title)
        {
            var sb = new StringBuilder();
            bool gap = false;
            foreach (char ch in WebUtility.HtmlDecode(title ?? "").Normalize(NormalizationForm.FormKC))
            {
                if (char.IsLetterOrDigit(ch))
                {
                    if (gap && sb.Length > 0) sb.Append(' ');
                    sb.Append(char.ToLowerInvariant(ch));
                    gap = false;
                }
                else gap = true;
            }
            return sb.ToString();
        }

        // Crossref ranks reviews and recommendations of a paper above the paper itself for title-only
        // queries; adding the first author's surname and the year brings the original record back.
        internal static string BuildBibliographicQuery(string title, string firstAuthorLastName, string year)
        {
            var parts = new List<string> { (title ?? "").Trim() };
            string surname = (firstAuthorLastName ?? "").Trim();
            if (surname.Length >= 2 && surname.Any(char.IsLetter) && !surname.StartsWith("(")) parts.Add(surname);
            string y = (year ?? "").Trim();
            if (Regex.IsMatch(y, @"^(1[5-9]|20)\d\d$")) parts.Add(y);
            return String.Join(" ", parts);
        }

        internal static int UniqueTitleIndex(string title, IEnumerable<string> titles)
        {
            string key = NormalizeTitle(title);
            if (key.Length < 20) return -1;
            int index = 0, match = -1;
            foreach (string candidate in titles)
            {
                if (NormalizeTitle(candidate) == key)
                {
                    if (match >= 0) return -1;
                    match = index;
                }
                index++;
            }
            return match;
        }

        internal static string NormalizeTagText(string text)
        {
            return Regex.Replace((text ?? "").Normalize(NormalizationForm.FormKC).ToLowerInvariant(),
                @"[^\p{L}\p{Nd}]+", " ").Trim();
        }

        internal static List<string> ExtractKeywords(string bibKeywords, string firstPage)
        {
            string keywords = bibKeywords ?? "";
            // OCR is flattened, so require a recognizable end heading or end of page.
            var section = Regex.Match(firstPage ?? "",
                @"(?i)\b(?:key\s*words?|kulcsszavak)\s*[:\-–]\s*(.{3,400}?)(?=\s+(?:jel\s+(?:codes?|classification)|abstract|introduction|bevezetés|1\s*\.\s+introduction)\b|$)");
            if (section.Success) keywords += ";" + section.Groups[1].Value;
            return Regex.Split(keywords, @"[;,]")
                .Select(x => x.Trim().TrimEnd('.'))
                .Where(x => x.Length >= 3 && x.Length <= 80 &&
                    Regex.IsMatch(x, @"^[\p{L}\p{Nd}][\p{L}\p{Nd}\s\-–/()&]+$") &&
                    x.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Length <= 6)
                .ToList();
        }

        private static readonly HashSet<string> Generic = new HashSet<string>(StringComparer.Ordinal)
        {
            "article", "paper", "study", "research", "analysis", "review", "read",
            "unread", "todo", "draft", "cikk", "kutatás", "elemzés", "tanulmány"
        };

        internal static List<string> SuggestTags(string title, string abstractText,
            IEnumerable<string> explicitTags, IEnumerable<string> libraryTags,
            IEnumerable<string> documentTags, bool reuseOnly, int maximum)
        {
            var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string tag in libraryTags.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string key = NormalizeTagText(tag);
                if (key.Length >= 3 && !existing.ContainsKey(key)) existing.Add(key, tag.Trim());
            }
            var already = new HashSet<string>(documentTags.Select(NormalizeTagText), StringComparer.OrdinalIgnoreCase);
            var proposed = new List<string>();
            if (maximum <= 0) return proposed;
            foreach (string tag in explicitTags)
            {
                string key = NormalizeTagText(tag);
                if (key.Length < 3 || already.Contains(key) || Generic.Contains(key)) continue;
                if (existing.TryGetValue(key, out string canonical)) proposed.Add(canonical);
                else if (!reuseOnly) proposed.Add(tag.Trim().ToLowerInvariant());
                else continue;
                already.Add(key);
                if (proposed.Count >= maximum) return proposed;
            }
            string titleText = " " + NormalizeTagText(title) + " ";
            string allText = " " + NormalizeTagText((title ?? "") + " " + (abstractText ?? "")) + " ";
            foreach (var pair in existing.OrderByDescending(x => x.Key.Length).ThenBy(x => x.Key, StringComparer.Ordinal))
            {
                if (proposed.Count >= maximum) break;
                if (already.Contains(pair.Key) || Generic.Contains(pair.Key)) continue;
                // Single words need to be substantial and occur in the title itself.
                string haystack = pair.Key.Contains(" ") ? allText : titleText;
                if (!pair.Key.Contains(" ") && pair.Key.Length < 5) continue;
                if (haystack.IndexOf(" " + pair.Key + " ", StringComparison.Ordinal) < 0) continue;
                proposed.Add(pair.Value);
                already.Add(pair.Key);
            }
            return proposed;
        }
    }
}
