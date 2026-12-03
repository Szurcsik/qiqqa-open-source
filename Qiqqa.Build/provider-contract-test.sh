#!/usr/bin/env bash
# Live contract test for the metadata providers used by PDFMetadataInferenceFromBibTeXSearch.cs:
# the same endpoints, parameters and response fields, checked against a known article.
set -euo pipefail

TITLE='Array programming with NumPy'
DOI='10.1038/s41586-020-2649-2'
UA='Qiqqa-Crossref/1.0 (https://github.com/Szurcsik/qiqqa-open-source)'
norm() { tr '[:upper:]' '[:lower:]' | sed -E 's/[^[:alnum:]]+/ /g; s/^ +| +$//g'; }
enc() { jq -rn --arg v "$1" '$v|@uri'; }
want=$(printf '%s' "$TITLE" | norm)

crossref_matches() { # $1 = query.bibliographic string; prints exact-title DOIs
  local json
  json=$(curl -fsS --max-time 30 -A "$UA" -H 'Accept: application/json' \
    "https://api.crossref.org/works?rows=20&query.bibliographic=$(enc "$1")")
  jq -r '.message.items[:5][] | "  candidate: \(.DOI)  \(.title[0] // "<no title>")"' <<<"$json" >&2
  jq -r '.message.items[] | [.DOI, (.title[0] // "")] | @tsv' <<<"$json" |
    while IFS=$'\t' read -r d t; do if [ "$(printf '%s' "$t" | norm)" = "$want" ]; then echo "${d,,}"; fi; done | sort -u
}
echo "== Crossref search, title only (what the app sends today)"
m_title=$(crossref_matches "$TITLE"); echo "exact-title DOIs: ${m_title:-<none>}"
sleep 2
echo "== Crossref search, title + first author + year"
m_full=$(crossref_matches "$TITLE Harris 2020"); echo "exact-title DOIs: ${m_full:-<none>}"
grep -qx "${DOI,,}" <<<"$m_title" || echo "WARN: title-only query misses $DOI"
grep -qx "${DOI,,}" <<<"$m_title" || grep -qx "${DOI,,}" <<<"$m_full" || { echo "FAIL: $DOI not found by either query"; exit 1; }

sleep 2
echo "== Crossref BibTeX transform"
bib=$(curl -fsS --max-time 30 -A "$UA" -H 'Accept: application/x-bibtex' \
  "https://api.crossref.org/works/$(enc "$DOI")/transform")
echo "$bib" | head -5
grep -qE '^ *@article\{' <<<"$bib" || { echo 'FAIL: transform did not return a BibTeX @article'; exit 1; }
grep -qi 'numpy' <<<"$bib" || { echo 'FAIL: BibTeX has no matching title'; exit 1; }

echo "== OpenAlex search"
if [ -z "${OPENALEX_API_KEY:-}" ]; then
  echo 'SKIP: OPENALEX_API_KEY secret not set (the app skips the OpenAlex fallback in that case)'
  exit 0
fi
oa=$(curl -fsS --max-time 30 -A "$UA" \
  "https://api.openalex.org/works?per_page=5&search=$(enc "$TITLE")&api_key=$(enc "$OPENALEX_API_KEY")")
hit=$(jq -c --arg want "$want" '[.results[] | select((.title // "" | ascii_downcase | gsub("[^a-z0-9]+"; " ") | ltrimstr(" ") | rtrimstr(" ")) == $want)] | first' <<<"$oa")
[ "$hit" != "null" ] || { echo 'FAIL: OpenAlex returned no exact-title match'; exit 1; }
jq -r '"type=\(.type) year=\(.publication_year) doi=\(.doi) authors=\(.authorships|length) venue=\(.primary_location.source.display_name)"' <<<"$hit"
jq -e '.type and .publication_year and .id and (.authorships|length>0) and (.authorships[0].author.display_name)' <<<"$hit" >/dev/null \
  || { echo 'FAIL: OpenAlex record lacks fields used to build BibTeX'; exit 1; }
echo 'All provider contract checks passed.'
