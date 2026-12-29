#!/usr/bin/env python3
"""
Independent check of a Category Parameter Export workbook (1.16 layout) - openpyxl and the raw sheet XML, no plugin code.
Usage: category_check.py <new.xlsx> <baseline.xlsx> [<new recalculated by LibreOffice>.xlsx]

1. Data: every category sheet and the BOQ cell for cell against a baseline export of the same fixture (1.15.0, whose data
   was verified against the fixture in 1.0-1.6). Expected differences only: row 2 (new counts line) and 'Source Row #'
   (text "123" -> number 123).
2. Parameter Index: every parameter column of every category sheet listed once, with its tab and header, and the number
   of elements with a value recounted here from the sheet; fill rate and Empty / Partial / Full recomputed.
3. Layout, from the sheet XML: zebra and grid as conditional formats over the table, no blank cells except group-start
   columns, an explicit 18 pt height on every data row, frozen header (and Name column), 'number stored as text' switched off, Tahoma only,
   no merged cells, red header fill.
4. Checks: every result PASS (cached values; with the LibreOffice copy also after a full recalculation, and the
   Parameter Index COUNTA formulas recomputed by LibreOffice equal to the recount).
Exit 0 when everything matches.
"""
import re
import sys
import zipfile
from collections import defaultdict

import openpyxl
from openpyxl.utils import get_column_letter

FIXED = ("Summary", "BOQ", "Parameter Index", "Checks", "Method & Assumptions")
fails = []


def check(ok, text):
    if not ok:
        fails.append(text)


def rows_of(wb, name):
    return [list(r) for r in wb[name].iter_rows(values_only=True)]


def main():
    new_path, old_path = sys.argv[1], sys.argv[2]
    recalc_path = sys.argv[3] if len(sys.argv) > 3 else None
    new = openpyxl.load_workbook(new_path, read_only=True, data_only=True)
    old = openpyxl.load_workbook(old_path, read_only=True, data_only=True)

    old_sheets = old.sheetnames
    expected = [s for s in old_sheets if s not in ("Checks", "Method & Assumptions")] + ["Parameter Index", "Checks", "Method & Assumptions"]
    check(new.sheetnames == expected, "sheet order %s" % new.sheetnames)
    cats = [s for s in new.sheetnames if s not in FIXED]

    # ---------------------------------------------------------------- 1. data vs baseline
    filled = {}            # (sheet, column index 1-based) -> elements with a value (recount)
    headers = {}           # (sheet, col) -> (tab, header)
    n_rows = {}
    titles = {}            # sheet -> A1 (the category)
    group_rows = {}        # sheet -> row 3 (tab group labels)
    compared = 0
    for name in cats + ["BOQ"]:
        a, b = rows_of(new, name), rows_of(old, name)
        check(len(a) == len(b), "%s: %d rows, baseline %d" % (name, len(a), len(b)))
        first_data = 4 if name == "BOQ" else 5
        hdr_row = (3 if name == "BOQ" else 4) - 1
        src_col = None
        if name != "BOQ":
            hdr = b[hdr_row]
            src_col = next((i for i, v in enumerate(hdr) if v == "Source Row #"), None)
            check(src_col is not None, "%s: no 'Source Row #' header" % name)
        for r, (ra, rb) in enumerate(zip(a, b), start=1):
            width = max(len(ra), len(rb))
            ra = ra + [None] * (width - len(ra))
            rb = rb + [None] * (width - len(rb))
            if r == 2 and name != "BOQ":
                check(isinstance(ra[0], str) and "element(s)" in ra[0], "%s: row 2 counts line missing" % name)
                continue
            for c in range(width):
                va, vb = ra[c], rb[c]
                if va == "" : va = None
                if vb == "" : vb = None
                if name != "BOQ" and c == src_col and r >= first_data:
                    check(isinstance(va, (int, float)) and str(int(va)) == vb, "%s R%dC%d: Source Row # %r vs %r" % (name, r, c + 1, va, vb))
                    continue
                if name != "BOQ" and r == 1 and c > 0:
                    # the '<- Summary' link moved nowhere; the subtitle moved from B1 to A2
                    if vb is not None and str(vb).startswith("Live Navisworks export"):
                        continue
                if va != vb:
                    check(False, "%s R%dC%d: %r vs baseline %r" % (name, r, c + 1, va, vb))
                compared += 1
        if name == "BOQ":
            continue
        # recount values per column from the NEW sheet
        hdr = a[hdr_row]
        groups = a[2]
        titles[name] = a[0][0]
        group_rows[name] = groups
        tab = None
        n = next(i for i, v in enumerate(hdr) if v == "Source Row #") + 1
        for c in range(n):
            if groups[c] not in (None, ""):
                tab = groups[c]
            headers[(name, c + 1)] = (tab, hdr[c])
            filled[(name, c + 1)] = sum(1 for row in a[4:] if c < len(row) and row[c] not in (None, ""))
        n_rows[name] = len(a) - 4
    print("data: %d cells compared against the baseline on %d category sheets + BOQ" % (compared, len(cats)))

    # ---------------------------------------------------------------- 2. Parameter Index
    idx = rows_of(new, "Parameter Index")
    check(idx[2][:8] == ["Category", "Tab", "Parameter", "Column", "Elements with a value", "Elements on the sheet", "Filled (%)", "Coverage"],
          "index header %s" % idx[2][:8])
    listed = set()
    summary = rows_of(new, "Summary")
    sheet_of = {t: s for s, t in titles.items()}        # category (A1 title) -> sheet
    for k, r in enumerate(idx[3:], start=4):
        cat, tab, par, col, e, f, g, h = r[:8]
        sheet = sheet_of.get(cat)
        if sheet is None:
            check(False, "index row %d: no sheet for category %r" % (k, cat))
            continue
        ci = openpyxl.utils.column_index_from_string(col)
        listed.add((sheet, ci))
        t, hd = headers.get((sheet, ci), (None, None))
        check((t, hd) == (tab, par), "index row %d: %s!%s is %r > %r, index says %r > %r" % (k, sheet, col, t, hd, tab, par))
        check(e == filled.get((sheet, ci)), "index row %d: %s!%s values %r, recount %r" % (k, sheet, col, e, filled.get((sheet, ci))))
        check(f == n_rows[sheet], "index row %d: elements %r, sheet has %r" % (k, f, n_rows[sheet]))
        exp_g = 0 if f == 0 else filled[(sheet, ci)] / f
        check(abs((g or 0) - exp_g) < 1e-9, "index row %d: filled %% %r vs %r" % (k, g, exp_g))
        exp_h = "Empty" if filled[(sheet, ci)] == 0 else "Full" if filled[(sheet, ci)] == f else "Partial"
        check(h == exp_h, "index row %d: coverage %r vs %r" % (k, h, exp_h))
    last_col = {}
    for (sh, c) in headers:
        last_col[sh] = max(last_col.get(sh, 0), c)
    params = {(sh, c) for (sh, c) in headers if 1 < c < last_col[sh]}     # first = fixed Category, last = Source Row #
    check(listed == params, "index lists %d columns, sheets have %d parameter columns" % (len(listed), len(params)))
    cov = defaultdict(int)
    for r in idx[3:]:
        cov[r[7]] += 1
    print("parameter index: %d rows, coverage %s" % (len(idx) - 3, dict(cov)))

    # ---------------------------------------------------------------- 3. layout from the XML
    z = zipfile.ZipFile(new_path)
    wbx = z.read("xl/workbook.xml").decode()
    rels = z.read("xl/_rels/workbook.xml.rels").decode()
    target = dict(re.findall(r'Id="([^"]+)"[^>]*Target="([^"]+)"', rels))
    part = {n: "xl/" + target[rid] for n, rid in re.findall(r'<sheet name="([^"]+)" sheetId="\d+" r:id="([^"]+)"', wbx)}
    styles = z.read("xl/styles.xml").decode()
    fonts = set(re.findall(r'<name val="([^"]+)"', styles))
    check(fonts == {"Tahoma"}, "fonts %s" % fonts)
    check("FFC70D19" in styles, "red header fill missing")
    for name, p in part.items():
        x = z.read(p).decode()
        check("<mergeCell" not in x, "%s: merged cells" % name)
        if name not in cats:
            continue
        last_row = 4 + n_rows[name]
        ncol = max(c for (s, c) in headers if s == name)
        lastc = get_column_letter(ncol)
        check('sqref="A5:%s%d"><cfRule type="expression"' % (lastc, last_row) in x and "<formula>MOD(ROW(),2)=0</formula>" in x,
              "%s: zebra rule over A5:%s%d" % (name, lastc, last_row))
        check("<formula>ROW()&gt;0</formula>" in x, "%s: grid rule missing" % name)
        check('numberStoredAsText="1"' in x, "%s: number-stored-as-text not switched off" % name)
        data_rows = re.findall(r'<row r="(\d+)"([^>]*)>', x)
        bad_h = [r for r, attrs in data_rows if int(r) >= 5 and 'ht="18" customHeight="1"' not in attrs]
        check(not bad_h, "%s: %d data row(s) without the 18 pt height" % (name, len(bad_h)))
        name_frozen = headers.get((name, 2), (None, None))[1] == "Name"
        check(('xSplit="2"' in x) == name_frozen and 'ySplit="4"' in x, "%s: frozen panes (Name column %s)" % (name, name_frozen))
        # blank cells only in group-start columns
        g3 = group_rows[name]
        starts = {c for (s, c) in headers if s == name and c - 1 < len(g3) and g3[c - 1] not in (None, "")}
        blanks = re.findall(r'<c r="([A-Z]+)(\d+)" s="\d+"\s*/>', x)
        bad = [b for b in blanks if int(b[1]) >= 5 and openpyxl.utils.column_index_from_string(b[0]) not in starts]
        check(not bad, "%s: %d blank cells outside group-start columns (e.g. %s)" % (name, len(bad), bad[:3]))

    # ---------------------------------------------------------------- 4. Checks
    res = [r[3] for r in rows_of(new, "Checks") if len(r) > 3 and r[3] in ("PASS", "FAIL", "REVIEW")]
    check(res and all(v == "PASS" for v in res), "cached Checks %s" % dict((v, res.count(v)) for v in set(res)))
    overall = next((r[1] for r in summary if r and r[0] == "Checks - overall result"), None)
    check(overall == "PASS", "Summary overall result %r" % overall)
    if recalc_path:
        lo = openpyxl.load_workbook(recalc_path, read_only=True, data_only=True)
        res2 = [r[3] for r in lo["Checks"].iter_rows(values_only=True) if len(r) > 3 and r[3] in ("PASS", "FAIL", "REVIEW")]
        check(res2 == res, "LibreOffice Checks %s" % dict((v, res2.count(v)) for v in set(res2)))
        idx2 = [list(r) for r in lo["Parameter Index"].iter_rows(values_only=True)][3:]
        diff = [k for k, (r1, r2) in enumerate(zip(idx[3:], idx2), start=4) if r1[4] != r2[4] or r1[7] != r2[7]]
        check(not diff and len(idx2) == len(idx) - 3, "LibreOffice Parameter Index differs in %d row(s), e.g. %s" % (len(diff), diff[:3]))
        print("LibreOffice recalculation: %d Checks results, %d Parameter Index rows recomputed" % (len(res2), len(idx2)))

    for f in fails[:30]:
        print("FAIL", f)
    print("RESULT", "PASS" if not fails else "FAIL (%d)" % len(fails))
    return 0 if not fails else 1


if __name__ == "__main__":
    sys.exit(main())
