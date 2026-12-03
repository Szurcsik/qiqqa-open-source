// Qiqqa metadata dump for stock MuPDF: `mutool run qiqqa-metadump.js <file.pdf> [password]`
// Emits the subset of the GerHobbelt-fork `mutool metadump` JSON that MuPDFRenderer.ParseDocumentMetaInfo() reads.
var M = (typeof mupdf !== "undefined") ? mupdf : this;
var args = (typeof scriptArgs !== "undefined") ? scriptArgs : [];
var path = args[0];
var password = args.length > 1 ? args[1] : null;
var errors = [];

function tryGet(fn, fallback) {
	try { var v = fn(); return (v === undefined) ? fallback : v; }
	catch (e) { errors.push(String(e)); return fallback; }
}
function meta(doc, key) {
	var v = tryGet(function () { return doc.getMetaData(key); }, null);
	return (v === undefined || v === null || v === "") ? null : String(v);
}
function rect(r) {
	if (!r) return null;
	if (r.length === 4) return [r[0], r[1], r[2], r[3]];
	return [r.x0, r.y0, r.x1, r.y1];
}
function outline(items) {
	var out = [];
	for (var i = 0; items && i < items.length; i++) {
		var it = items[i];
		out.push({ Title: it.title || null, ExternalLink: it.uri || null, IsOpen: !!it.open, Children: outline(it.down) });
	}
	return out;
}

function dump() {
	if (!path) throw new Error("usage: mutool run qiqqa-metadump.js <file> [password]");
	var doc = M.Document.openDocument(path);
	var needsPassword = tryGet(function () { return doc.needsPassword(); }, false);
	var emptyPasswordWorked = false;
	if (needsPassword) {
		if (password !== null && doc.authenticatePassword(password)) {
			// authenticated with the supplied password
		} else if (doc.authenticatePassword("")) {
			emptyPasswordWorked = true;
		} else {
			return [{ DocumentFilePath: path, Type: "error", FailureMessage: "Document needs a password",
				DocumentGeneralInfo: { NeedsPassword: true } }];
		}
	}

	var pages = doc.countPages();
	var pageInfo = [];
	// Bounds of the first page only: the full page walk is what makes metadump slow on big documents.
	if (pages > 0) {
		var b = tryGet(function () { var p = doc.loadPage(0); return rect(p.getBounds()); }, null);
		pageInfo.push({ PageNumber: 1, PageBounds: b });
	}
	var info = {};
	["Title", "Author", "Subject", "Keywords", "Creator", "Producer", "CreationDate", "ModDate"].forEach(function (k) {
		var v = meta(doc, "info:" + k);
		if (v !== null) info[k] = v;
	});
	var encryption = meta(doc, "encryption");
	var format = meta(doc, "format");

	return [{
		DocumentFilePath: path,
		GlobalInfo: {
			Version: format,
			Info: info,
			Pages: pages,
			Chapters: tryGet(function () { return doc.countChapters ? doc.countChapters() : 1; }, 1),
			DocumentOutlines: tryGet(function () { return outline(doc.loadOutline()); }, [])
		},
		FirstPage: pages > 0 ? 1 : 0,
		LastPage: pages,
		PageInfo: pageInfo,
		DocumentGeneralInfo: {
			Title: info.Title || null,
			Author: info.Author || null,
			Format: format,
			Encryption: encryption,
			PDF_Creator: info.Creator || null,
			PDF_Producer: info.Producer || null,
			Subject: info.Subject || null,
			Keywords: info.Keywords || null,
			Creation_Date: info.CreationDate || null,
			Modification_Date: info.ModDate || null,
			WasRepaired: tryGet(function () { return doc.isPDF() && doc.wasRepaired ? doc.wasRepaired() : false; }, false),
			NeedsPassword: needsPassword,
			WasCryptedWithEmptyPassword: emptyPasswordWorked
		}
	}];
}

var result;
try {
	result = dump();
} catch (e) {
	result = [{ DocumentFilePath: path || null, Type: "error", FailureMessage: String(e) }];
}
if (errors.length > 0 && result[0] && !result[0].FailureMessage)
	result[0].ScriptWarnings = errors;
print(JSON.stringify(result));
