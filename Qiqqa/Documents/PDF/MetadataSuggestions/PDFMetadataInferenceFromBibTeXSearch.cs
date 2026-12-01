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
            // Don't allow info to be sent if they have turned off feedback
            if (!ConfigurationManager.Instance.ConfigurationRecord.Feedback_UtilisationInfo)
            {
                return false;
            }

            // Don't allow if there has been a recent problem connecting to bibtexsearch
            if (MustBackoff()) return false;
            if (!pdf_document.DocumentExists) return false;
            if (!String.IsNullOrEmpty(pdf_document.BibTex)) return false;
            if (pdf_document.AutoSuggested_BibTeXSearch) return false;
            if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_AutomaticallyAssociateBibTeX) return false;

            Logging.Info("{0} requires PDFMetadataInferenceFromBibTeXSearch", pdf_document.Fingerprint);
            return true;
        }

        internal static bool InferBibTeX(PDFDocument pdf_document, bool manual_override)
        {
            if (MustBackoff() && !manual_override) return false;
            if (!pdf_document.DocumentExists) return false;
            if (!String.IsNullOrEmpty(pdf_document.BibTex)) return false;
            if (pdf_document.AutoSuggested_BibTeXSearch && !manual_override) return false;
            if (!ConfigurationManager.Instance.ConfigurationRecord.Metadata_AutomaticallyAssociateBibTeX && !manual_override) return false;


            string title = pdf_document.TitleCombined ?? String.Empty;

            title = title.Trim();
            if (String.IsNullOrEmpty(title)) return false;
            if (title.Length < 10) return false;

            // If there is only a single word in the title, it is not useful to us...
            if (-1 == title.IndexOf(' ')) return false;

            // Unwanted automatic titles
            if (Constants.TITLE_UNKNOWN == title || pdf_document.DownloadLocation == title) return false;

            // Get the search results!
            string json = DoSearch(title);
            if (null != json)
            {
                pdf_document.AutoSuggested_BibTeXSearch = true;
                pdf_document.Bindable.NotifyPropertyChanged(nameof(pdf_document.AutoSuggested_BibTeXSearch));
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
                    if (!BibTeXGoodnessOfFitEstimator.DoesBibTeXMatchDocument(bibtex_item, pdf_document, out search_result_set)) continue;

                    // Does the title match sufficiently to the bibtex
                    {
                        string title_string = BibTexTools.GetTitle(bibtex_item);
                        string title_string_tolower = title_string.Trim().ToLower();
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

                    if (!String.IsNullOrEmpty(pdf_document.BibTex)) return false;
                    pdf_document.BibTex = bibtex_choices[0];
                    pdf_document.Bindable.NotifyPropertyChanged(nameof(pdf_document.BibTex));

                    FeatureTrackingManager.Instance.UseFeature(Features.BibTeX_BibTeXSearchMatch);

                    return true;
                }
            }

            return false;
        }

        // Serialize requests and back off on temporary provider failures.
        private static readonly object CrossrefLock = new object();
        private static DateTime nextRequestUtc = DateTime.MinValue;

        private static bool MustBackoff()
        {
            lock (CrossrefLock) return DateTime.UtcNow < nextRequestUtc;
        }

        private static string DownloadCrossref(string url, string accept)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.UserAgent = "Qiqqa-Crossref/1.0 (https://github.com/Szurcsik/qiqqa-open-source)";
            request.Accept = accept;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 15000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static string NormalizeTitle(string title)
        {
            var sb = new StringBuilder();
            foreach (char ch in WebUtility.HtmlDecode(title ?? "").Normalize(NormalizationForm.FormKC))
                if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        // Return the legacy result shape so existing PDF author verification remains active.
        private static string DoSearch(string title)
        {
            lock (CrossrefLock)
            {
                if (DateTime.UtcNow < nextRequestUtc) return null;
                try
                {
                    string url = "https://api.crossref.org/works?rows=5&query.bibliographic=" + Uri.EscapeDataString(title);
                    var items = JObject.Parse(DownloadCrossref(url, "application/json"))["message"]?["items"] as JArray;
                    var matches = new List<string>();
                    string normalized = NormalizeTitle(title);
                    if (items != null && normalized.Length >= 20)
                    {
                        foreach (var item in items)
                        {
                            string candidate = (string)(item["title"] as JArray)?.First;
                            string doi = (string)item["DOI"];
                            if (String.IsNullOrWhiteSpace(doi) || NormalizeTitle(candidate) != normalized) continue;
                            if (!matches.Contains(doi)) matches.Add(doi);
                        }
                    }
                    // Ambiguous exact-title records must be reviewed manually.
                    var result = new JArray();
                    if (matches.Count == 1)
                    {
                        System.Threading.Thread.Sleep(1100);
                        string bibtex = DownloadCrossref("https://api.crossref.org/works/" +
                            Uri.EscapeDataString(matches[0]) + "/transform/application/x-bibtex", "application/x-bibtex");
                        if (!String.IsNullOrWhiteSpace(bibtex))
                            result.Add(new JObject { ["_source"] = new JObject { ["bibtex"] = bibtex } });
                    }
                    return result.ToString(Formatting.None);
                }
                catch (Exception ex)
                {
                    nextRequestUtc = DateTime.UtcNow.AddMinutes(2);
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
    }
}
