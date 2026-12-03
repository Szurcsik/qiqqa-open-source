using Qiqqa.Documents.PDF.MetadataSuggestions;
using System;
using System.Linq;

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
}
const string title = "Spatial interdependencies of municipal fiscal autonomy";
Check(ResearchAutomationRules.NormalizeTitle("Public–Service &amp; Finance") == "public service finance", "HTML and punctuation");
Check(ResearchAutomationRules.NormalizeTitle("ab c") != ResearchAutomationRules.NormalizeTitle("a bc"), "word boundaries");
Check(ResearchAutomationRules.NormalizeTitle("Árvíztűrő tükörfúrógép") == "árvíztűrő tükörfúrógép", "Hungarian accents");
Check(ResearchAutomationRules.UniqueTitleIndex(title, new[] {"Unrelated", title.ToUpperInvariant()}) == 1, "unique title");
Check(ResearchAutomationRules.UniqueTitleIndex(title, new[] {title, title}) == -1, "ambiguous title rejected");
Check(ResearchAutomationRules.UniqueTitleIndex(title, new[] {"Unrelated"}) == -1, "missing title rejected");
Check(ResearchAutomationRules.UniqueTitleIndex("short", new[] {"short"}) == -1, "short title rejected");
var keys = ResearchAutomationRules.ExtractKeywords("Fiscal autonomy; spatial economics",
    "Abstract: text Keywords: intermunicipal cooperation, depopulation JEL classification: H77 Introduction text");
Check(keys.Contains("intermunicipal cooperation") && keys.Contains("depopulation") && !keys.Any(x => x.Contains("JEL")), "OCR keyword boundaries");
Check(ResearchAutomationRules.ExtractKeywords("", "Kulcsszavak: területi versenyképesség; közszolgáltatás Bevezetés").Count == 2, "Hungarian keywords");
var library = new[] {"Fiscal Autonomy", "Spatial economics", "depopulation", "autonomy", "read", "research"};
var tags = ResearchAutomationRules.SuggestTags(title, "Spatial economics and regional development",
    new[] {"fiscal-autonomy", "new topic", "Fiscal Autonomy"}, library, new[] {"depopulation"}, false, 8);
Check(tags.Contains("Fiscal Autonomy") && tags.Count(x => x == "Fiscal Autonomy") == 1, "canonical existing tag");
Check(tags.Contains("new topic") && tags.Contains("Spatial economics"), "new author keyword and existing abstract phrase");
Check(!tags.Contains("depopulation") && !tags.Contains("read"), "no duplicate or unrelated tags");
var restricted = ResearchAutomationRules.SuggestTags(title, "", new[] {"new topic"}, library, Array.Empty<string>(), true, 8);
Check(!restricted.Contains("new topic") && restricted.Contains("Fiscal Autonomy"), "reuse-only mode");
var limited = ResearchAutomationRules.SuggestTags(title, "", new[] {"alpha beta", "gamma delta", "epsilon zeta"}, library, Array.Empty<string>(), false, 2);
Check(limited.Count == 2, "maximum tags");
var boundary = ResearchAutomationRules.SuggestTags("Decentralization in municipalities", "", Array.Empty<string>(),
    new[] {"centralization"}, Array.Empty<string>(), true, 8);
Check(boundary.Count == 0, "no substring false match");
Check(ResearchAutomationRules.BuildBibliographicQuery("Array programming with NumPy", "Harris", "2020") == "Array programming with NumPy Harris 2020", "query with author and year");
Check(ResearchAutomationRules.BuildBibliographicQuery("Array programming with NumPy", "(unknown authors)", "(unknown year)") == "Array programming with NumPy", "unknown author and year omitted");
Check(ResearchAutomationRules.BuildBibliographicQuery(" Title words here ", null, "20201") == "Title words here", "invalid year omitted");
Console.WriteLine("All research automation rule checks passed.");
