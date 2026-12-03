using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Qiqqa.Common.Configuration;
using Qiqqa.Documents.PDF.Search;
using Qiqqa.UtilisationTracking;
using Utilities;
using Utilities.BibTex;
using Utilities.BibTex.Parsing;
using Utilities.Files;
using Utilities.Internet;
using Utilities.Language;
using Utilities.Strings;
using Directory = Alphaleonis.Win32.Filesystem.Directory;
using File = Alphaleonis.Win32.Filesystem.File;
using Path = Alphaleonis.Win32.Filesystem.Path;


namespace Qiqqa.Documents.PDF.MetadataSuggestions
{
    internal class PDFMetadataInferenceFromBibTeXSearch
    {


        internal static bool NeedsProcessing(PDFDocument pdf_document)
        {
            if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_UseResearchProviders) return false;
            if (pdf_document.Deleted) return false;

            // Respect provider backoff
            if (MustBackoff()) return false;
            if (!pdf_document.DocumentExists) return false;
            if (!String.IsNullOrEmpty(pdf_document.BibTex)) return false;
            if (pdf_document.AutoSuggested_ResearchMetadataV1) return false;
            if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_AutomaticallyAssociateBibTeX) return false;

            Logging.Info("{0} requires PDFMetadataInferenceFromBibTeXSearch", pdf_document.Fingerprint);
            return true;
        }

        internal static bool InferBibTeX(PDFDocument pdf_document, bool manual_override)
        {
            if (MustBackoff() && !manual_override) return false;
            if (!pdf_document.DocumentExists) return false;
            if (!String.IsNullOrEmpty(pdf_document.BibTex)) return false;
            if (pdf_document.AutoSuggested_ResearchMetadataV1 && !manual_override) return false;
            if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_UseResearchProviders) return false;
            if (pdf_document.Deleted || pdf_document.GetOCRText(1) == null) return false;
            if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_AutomaticallyAssociateBibTeX && !manual_override) return false;


            string title = pdf_document.TitleCombined ?? String.Empty;

            title = title.Trim();
            if (String.IsNullOrEmpty(title)) return false;
            if (title.Length < 10) return false;

            // If there is only a single word in the title, it is not useful to us...
            if (-1 == title.IndexOf(' ')) return false;

            // Unwanted automatic titles
            if (Constants.TITLE_UNKNOWN == title || pdf_document.DownloadLocation == title) return false;

            // Get the search results! Title, first author surname and year form the bibliographic query.
            string firstAuthor = null;
            string authors = pdf_document.AuthorsCombined;
            if (!String.IsNullOrWhiteSpace(authors) && Constants.UNKNOWN_AUTHORS != authors)
            {
                var names = NameTools.SplitAuthors(authors);
                if (names.Count > 0) firstAuthor = names[0].last_name;
            }
            string json = DoSearch(title, ResearchAutomationRules.BuildBibliographicQuery(title, firstAuthor, pdf_document.YearCombined));
            if (null != json)
            {
                object o = JsonConvert.DeserializeObject(json);
                JArray ja = (JArray)o;

                // Get the bibtexes that suit this document
                List<string> bibtex_choices = new List<string>();
                foreach (var jo in ja)
                {
                    var bibtex = jo["_source"]["bibtex"].ToString();
                    if (String.IsNullOrEmpty(bibtex)) continue;

                    BibTexItem bibtex_item = BibTexParser.ParseOne(bibtex, true);

                    // Does the bibtex match sufficiently? Empty bibtex will be handled accordingly: no fit/match
                    PDFSearchResultSet search_result_set;
                    if (bibtex_item == null || bibtex_item.Exceptions.Count != 0) continue;
                    if (!BibTeXGoodnessOfFitEstimator.DoesBibTeXMatchDocument(bibtex_item, pdf_document, out search_result_set)) continue;

                    // Does the title match sufficiently to the bibtex
                    {
                        string title_string = BibTexTools.GetTitle(bibtex_item);
                        if (String.IsNullOrWhiteSpace(title_string)) continue;
                        string title_string_tolower = title_string.Trim().ToLowerInvariant();
                        string title_tolower = title.Trim().ToLower();
                        double similarity = StringTools.LewensteinSimilarity(title_tolower, title_string_tolower);
                        if (0.75 > similarity) continue;
                    }

                    if (!bibtex.Contains(BibTeXActionComments.AUTO_BIBTEXSEARCH))
                    {
                        bibtex =
                            BibTeXActionComments.AUTO_BIBTEXSEARCH
                            + "\r\n"
                            + bibtex;
                    }

                    // If we get this far, we are happy with the bibtex
                    bibtex_choices.Add(bibtex);
                }

                // Pick the longest matching bibtex
                if (0 < bibtex_choices.Count)
                {
                    bibtex_choices.Sort(delegate (string a, string b)
                    {
                        if (a.Length > b.Length) return -1;
                        if (a.Length < b.Length) return +1;
                        return 0;
                    }
                    );

                    if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_UseResearchProviders || pdf_document.Deleted) return false;
                    if (!String.IsNullOrEmpty(pdf_document.BibTex)) return false;
                    pdf_document.BibTex = bibtex_choices[0];
                    pdf_document.AutoSuggested_ResearchMetadataV1 = true;
                    pdf_document.Bindable.NotifyPropertyChanged(nameof(pdf_document.AutoSuggested_ResearchMetadataV1));
                    pdf_document.Bindable.NotifyPropertyChanged(nameof(pdf_document.BibTex));

                    pdf_document.QueueToStorage();

                    return true;
                }
                // A completed lookup without a safe match remains for manual review.
                pdf_document.AutoSuggested_ResearchMetadataV1 = true;
                pdf_document.Bindable.NotifyPropertyChanged(nameof(pdf_document.AutoSuggested_ResearchMetadataV1));
            }

            return false;
        }

        // Serialize requests and back off on temporary provider failures.
        private static readonly object CrossrefLock = new object();
        private static DateTime nextRequestUtc = DateTime.MinValue;
        private static DateTime retryAfterUtc = DateTime.MinValue;

        private static bool MustBackoff()
        {
            lock (CrossrefLock) return DateTime.UtcNow < retryAfterUtc;
        }

        private static string DownloadCrossref(string url, string accept, string bearer = null)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Qiqqa-Crossref/1.0 (https://github.com/Szurcsik/qiqqa-open-source)";
            request.Accept = accept;
            if (!String.IsNullOrWhiteSpace(bearer))
            {
                request.AllowAutoRedirect = false;
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + bearer;
            }
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        // Return the legacy result shape so existing PDF author verification remains active.
        private static string DoSearch(string title, string bibliographicQuery)
        {
            lock (CrossrefLock)
            {
                if (DateTime.UtcNow < retryAfterUtc) return null;
                TimeSpan wait = nextRequestUtc - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) System.Threading.Thread.Sleep(wait);
                try
                {
                    string url = "https://api.crossref.org/works?rows=20&query.bibliographic=" + Uri.EscapeDataString(bibliographicQuery);
                    var items = JObject.Parse(DownloadCrossref(url, "application/json"))["message"]?["items"] as JArray;
                    var matches = new List<string>();
                    string normalized = ResearchAutomationRules.NormalizeTitle(title);
                    if (items != null && normalized.Length >= 20)
                    {
                        foreach (var item in items)
                        {
                            string candidate = (string)(item["title"] as JArray)?.First;
                            string doi = (string)item["DOI"];
                            if (String.IsNullOrWhiteSpace(doi) || ResearchAutomationRules.NormalizeTitle(candidate) != normalized) continue;
                            if (!matches.Contains(doi)) matches.Add(doi);
                        }
                    }
                    // Ambiguous exact-title records must be reviewed manually.
                    var result = new JArray();
                    if (matches.Count == 1)
                    {
                        System.Threading.Thread.Sleep(1100);
                        string bibtex = DownloadCrossref("https://api.crossref.org/works/" +
                            Uri.EscapeDataString(matches[0]) + "/transform", "application/x-bibtex");
                        if (!String.IsNullOrWhiteSpace(bibtex))
                            result.Add(new JObject { ["_source"] = new JObject { ["bibtex"] = bibtex } });
                    }
                    if (matches.Count == 0 && ConfigurationManager.Instance.ConfigurationRecord.Metadata_OpenAlexFallback)
                    {
                        // A missing OpenAlex key only disables the fallback; it must not pause Crossref lookups.
                        string apiKey = Environment.GetEnvironmentVariable("OPENALEX_API_KEY");
                        if (String.IsNullOrWhiteSpace(apiKey))
                        {
                            Logging.Warn("OpenAlex fallback skipped: OPENALEX_API_KEY is not set.");
                        }
                        else
                        {
                            System.Threading.Thread.Sleep(1100);
                            string bibtex = SearchOpenAlex(title, apiKey);
                            if (!String.IsNullOrWhiteSpace(bibtex))
                                result.Add(new JObject { ["_source"] = new JObject { ["bibtex"] = bibtex } });
                        }
                    }
                    return result.ToString(Formatting.None);
                }
                catch (Exception ex)
                {
                    retryAfterUtc = DateTime.UtcNow.AddMinutes(2);
                    Logging.Warn(ex, "Crossref metadata lookup failed; temporarily backing off.");
                    return null;
                }
                finally
                {
                    var minimum = DateTime.UtcNow.AddSeconds(2);
                    if (nextRequestUtc < minimum) nextRequestUtc = minimum;
                }
            }
        }
        private static string SearchOpenAlex(string title, string apiKey)
        {
            if (ResearchAutomationRules.NormalizeTitle(title).Length < 20) return null;
            // OpenAlex documents the key as the api_key query parameter.
            string url = "https://api.openalex.org/works?per_page=5&search=" + Uri.EscapeDataString(title)
                + "&api_key=" + Uri.EscapeDataString(apiKey);
            var results = JObject.Parse(DownloadCrossref(url, "application/json"))["results"] as JArray;
            if (results == null) return null;
            var titles = new List<string>();
            foreach (var work in results) titles.Add((string)work["title"]);
            int matchIndex = ResearchAutomationRules.UniqueTitleIndex(title, titles);
            if (matchIndex < 0) return null;
            var match = results[matchIndex];
            // Use structured OpenAlex fields rather than guessing a citation.
            string type = (string)match["type"];
            if (type != "article" && type != "book" && type != "book-chapter") return null;
            var authors = new List<string>();
            foreach (var authorship in (match["authorships"] as JArray ?? new JArray()))
            {
                string name = (string)authorship["author"]?["display_name"];
                if (!String.IsNullOrWhiteSpace(name)) authors.Add(name);
            }
            string year = (string)match["publication_year"];
            if (authors.Count == 0 || String.IsNullOrWhiteSpace(year)) return null;
            string id = (string)match["id"];
            if (String.IsNullOrWhiteSpace(id)) return null;
            var item = new BibTexItem { Type = type == "article" ? "article" : type == "book" ? "book" : "incollection", Key = "OpenAlex" + id.Substring(id.LastIndexOf('/') + 1) };
            item["title"] = (string)match["title"];
            item["author"] = String.Join(" and ", authors);
            item["year"] = year;
            string venue = (string)match["primary_location"]?["source"]?["display_name"];
            if (type == "article") item.SetIfHasValue("journal", venue);
            if (type == "book-chapter") item.SetIfHasValue("booktitle", venue);
            string doi = (string)match["doi"];
            if (!String.IsNullOrWhiteSpace(doi) && doi.StartsWith("https://doi.org/", StringComparison.OrdinalIgnoreCase))
                item["doi"] = doi.Substring("https://doi.org/".Length);
            var biblio = match["biblio"];
            item.SetIfHasValue("volume", (string)biblio?["volume"]);
            item.SetIfHasValue("number", (string)biblio?["issue"]);
            string first = (string)biblio?["first_page"];
            string last = (string)biblio?["last_page"];
            if (!String.IsNullOrWhiteSpace(first)) item["pages"] = String.IsNullOrWhiteSpace(last) || first == last ? first : first + "--" + last;
            item["url"] = id;
            return item.ToBibTex();
        }
    }
}
