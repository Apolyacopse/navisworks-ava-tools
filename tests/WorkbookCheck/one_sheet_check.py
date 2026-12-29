#!/usr/bin/env python3
"""
Independent check of a one-sheet Category Parameter Export workbook (1.17 layout 'All categories on one sheet') -
openpyxl and the raw sheet XML, no plugin code.
Usage: one_sheet_check.py <one-sheet.xlsx> <per-category.xlsx of the same fixture and options> [<one-sheet recalculated by LibreOffice>.xlsx]
       [--expect-left-out "Center Line=3102;Center line=4259"]

1. 'All Elements' against the per-category workbook (whose data is checked by category_check.py), element by element
   through 'Source Row #': the category, every parameter value, the column set (every per-category column except the
   Element tab's Family and Type, which move to the key columns), the key columns (Family / Type from the Element tab, else
   another tab; Length / Area / Volume parsed here from the panel text into m / m² / m³).
2. Order, re-implemented here: Category, key columns, the Element tab, then the other tabs A-Z with numbers read as
   numbers, parameter names the same inside every tab, BOQ Code and Source Row # last; rows by Category, Family, Type,
   Size / Detail, then Source Row #.
3. BOQ regrouped here from the element sheet: one line per Category + Family + Type + Detail (Detail re-derived from the
   rule stated on the Method sheet), the code on every element, counts, length / area / volume sums, unit by category (the
   lists stated on the Method sheet), BOQ Qty (rounded half away from zero), Measured, Note, codes, subtotals, grand totals,
   totals per unit, outline levels.
4. Checks: every result as expected (PASS, or REVIEW where the oracle itself finds unmeasured lines / quantities kept as
   text; rows shared with the per-category workbook have its result); Summary overall result.
5. Parameter Index recounted; layout from the XML (frozen panes, zebra / grid rules, 18 pt rows, fonts, no merged cells).
6. With the LibreOffice copy: Checks identical after a full recalculation, and every BOQ formula recomputed by LibreOffice
   equal to the oracle's values.
Exit 0 when everything matches.
"""
import re
import sys
import zipfile
from collections import OrderedDict, defaultdict
from decimal import Decimal, ROUND_HALF_UP

import openpyxl
from openpyxl.utils import column_index_from_string, get_column_letter

PRIMARY = "Element"
OWN_TABS = ["Element", "Revit Type"]     # the element's own tabs, in order (1.17.1 rule, stated on the Method sheet)
EXCLUDED = "center line"                 # category never exported, any letter case (1.17.1)
FIXED = ("Summary", "BOQ", "Parameter Index", "Checks", "Method & Assumptions")
LEAD = ["Family", "Type", "Length (m)", "Area (m²)", "Volume (m³)"]
fails = []
notes = []


def check(ok, text):
    if not ok:
        fails.append(text)
    return ok


def blank(v):
    return v is None or v == ""


def nat(s):
    """A-Z with digit runs compared as numbers (then fewer leading zeros first), digits before text, text case-insensitive."""
    s = "" if s is None else str(s)
    key = []
    for run in re.findall(r"[0-9]+|[^0-9]+", s):
        key.append((0, int(run), len(run)) if run[0] in "0123456789" else (1, run.lower()))
    return (tuple(key), s)


# ---------------------------------------------------------------- quantity text -> SI (written here, not taken from the plugin)
UNITS = {
    "length": {"m": 1.0, "mm": 0.001, "cm": 0.01, "dm": 0.1, "km": 1000.0, "ft": 0.3048, "in": 0.0254, "'": 0.3048, '"': 0.0254},
    "area": {"m²": 1.0, "m2": 1.0, "mm²": 1e-6, "mm2": 1e-6, "cm²": 1e-4, "cm2": 1e-4, "ft²": 0.09290304, "ft2": 0.09290304,
             "sq ft": 0.09290304, "in²": 0.00064516, "in2": 0.00064516},
    "volume": {"m³": 1.0, "m3": 1.0, "mm³": 1e-9, "mm3": 1e-9, "cm³": 1e-6, "cm3": 1e-6, "ft³": 0.028316846592,
               "ft3": 0.028316846592, "cu ft": 0.028316846592, "in³": 0.000016387064, "in3": 0.000016387064, "l": 0.001, "L": 0.001},
}
BARE_FEET = {"length": 0.3048, "area": 0.09290304, "volume": 0.028316846592}


def number(text):
    t = re.sub(r"[\s  ]", "", text)
    if not re.fullmatch(r"[+-]?[0-9][0-9.,]*", t):
        return None
    if "." in t and "," in t:                      # the last one is the decimal separator
        dec = "." if t.rfind(".") > t.rfind(",") else ","
        t = t.replace("," if dec == "." else ".", "").replace(dec, ".")
    elif t.count(",") > 1 or t.count(".") > 1:     # a repeated separator groups thousands
        t = t.replace(",", "").replace(".", "")
    else:
        t = t.replace(",", ".")                    # one separator: decimal (Navisworks shows '3,300 m' for 3.3 m)
    try:
        return float(t)
    except ValueError:
        return None


def to_si(text, kind, bare_feet):
    if text is None:
        return None
    m = re.fullmatch(r"\s*([+-]?[0-9][0-9.,\s  ]*?)\s*([^0-9\s.,+-].*?)?\s*", str(text))
    if not m:
        return None
    n = number(m.group(1))
    if n is None:
        return None
    unit = (m.group(2) or "").strip()
    if unit == "":
        return n * BARE_FEET[kind] if bare_feet else None
    f = UNITS[kind].get(unit)
    return None if f is None else n * f


def round2(x):
    # as Excel's ROUND: the value at 15 significant digits, then half away from zero
    return float(Decimal("%.15g" % x).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP))


def rows_of(wb, name):
    return [list(r) for r in wb[name].iter_rows(values_only=True)]


def pad(r, n):
    return list(r) + [None] * (n - len(r))


def method_rules(wb):
    text = " ".join(str(r[0]) for r in wb["Method & Assumptions"].iter_rows(values_only=True) if r and r[0])
    m = re.search(r"Size / Detail = first non-blank of (.+?) \(", text)
    detail = [x.strip() for x in m.group(1).split("->")] if m else []
    units = {}
    m = re.search(r"BOQ Qty by category: length for (.+?); area for (.+?); volume for (.+?); a count", text)
    if m:
        for unit, grp in (("m", 1), ("m²", 2), ("m³", 3)):
            for c in m.group(grp).split(", "):
                units[c.strip().lower()] = unit
    bare = "a bare number is taken as Revit-internal feet" in text
    return detail, units, bare


def main():
    args = list(sys.argv[1:])
    expect_left = None
    if "--expect-left-out" in args:
        k = args.index("--expect-left-out")
        expect_left = {a.split("=")[0]: int(a.split("=")[1]) for a in args[k + 1].split(";") if a}
        del args[k:k + 2]
    one_path, cat_path = args[0], args[1]
    lo_path = args[2] if len(args) > 2 else None
    one = openpyxl.load_workbook(one_path, read_only=True, data_only=True)
    cat = openpyxl.load_workbook(cat_path, read_only=True, data_only=True)
    check(one.sheetnames == ["Summary", "All Elements", "BOQ", "Parameter Index", "Checks", "Method & Assumptions"],
          "sheet order %s" % one.sheetnames)
    detail_params, unit_of_cat, bare_feet = method_rules(one)
    check(detail_params and unit_of_cat, "Method sheet: detail rule %r, unit lists %d" % (detail_params, len(unit_of_cat)))

    # ---------------------------------------------------------------- per-category reference
    ref = {}                          # source row -> (category, {(tab, header): value})
    ref_cols = set()
    for name in [s for s in cat.sheetnames if s not in FIXED]:
        a = rows_of(cat, name)
        groups, hdr = a[2], a[3]
        n = len(hdr)
        tabs, tab = [], None
        for c in range(n):
            if not blank(groups[c] if c < len(groups) else None):
                tab = groups[c]
            tabs.append(tab)
        src_c = hdr.index("Source Row #")
        keys = [(tabs[c], hdr[c]) for c in range(n)]
        ref_cols.update(keys[1:src_c])
        for r in a[4:]:
            r = pad(r, n)
            src = int(r[src_c])
            check(src not in ref, "per-category: Source Row # %d twice" % src)
            ref[src] = (a[0][0], {keys[c]: r[c] for c in range(1, src_c) if not blank(r[c])})

    # ---------------------------------------------------------------- 1. All Elements vs the reference
    al = rows_of(one, "All Elements")
    groups, hdr = al[2], al[3]
    n = len(hdr)
    check(hdr[0] == "Category" and hdr[1:6] == LEAD and hdr[-2:] == ["BOQ Code", "Source Row #"], "All Elements headers %s ... %s" % (hdr[:6], hdr[-2:]))
    tabs, tab = [], None
    for c in range(n):
        if not blank(groups[c] if c < len(groups) else None):
            tab = groups[c]
        tabs.append(tab)
    check(groups[1] == "Key parameters" and "calculated" in str(al[1][0]), "row 3 B %r / counts line %r" % (groups[1], al[1][0]))
    pcols = list(range(6, n - 2))
    keys = [(tabs[c], hdr[c]) for c in range(n)]
    one_cols = [keys[c] for c in pcols]
    check(len(set(one_cols)) == len(one_cols), "duplicate (tab, header) columns on All Elements")
    expected_cols = ref_cols - {(PRIMARY, "Family"), (PRIMARY, "Type")}
    check(set(one_cols) == expected_cols, "column set: %d missing %s, %d extra %s" % (
        len(expected_cols - set(one_cols)), sorted(expected_cols - set(one_cols))[:5], len(set(one_cols) - expected_cols),
        sorted(set(one_cols) - expected_cols)[:5]))

    # ---- 2. column order
    order_tabs = list(OrderedDict.fromkeys(t for t, _ in one_cols))
    others = [t for t in order_tabs if t != PRIMARY]
    check((order_tabs[:1] == [PRIMARY] or PRIMARY not in order_tabs) and others == sorted(others, key=nat), "tab order %s" % order_tabs[:8])
    for t in order_tabs:
        names = [h for tt, h in one_cols if tt == t]
        first = next(i for i, k in enumerate(one_cols) if k[0] == t)
        check(one_cols[first:first + len(names)] == [(t, h) for h in names], "tab %r not contiguous" % t)
        check(names == sorted(names, key=nat), "tab %r: names not in natural order (e.g. %s)" % (t, names[:6]))

    data = [pad(r, n) for r in al[4:]]
    check(len(data) == len(ref), "All Elements has %d rows, the per-category sheets %d" % (len(data), len(ref)))
    compared = 0
    kept_text = 0
    seen = set()
    elem = []                         # per row: dict for the BOQ regroup
    for i, r in enumerate(data, start=5):
        src = r[-1]
        if not check(isinstance(src, (int, float)) and int(src) in ref, "row %d: Source Row # %r not in the reference" % (i, src)):
            continue
        src = int(src)
        check(src not in seen, "row %d: Source Row # %d twice" % (i, src))
        seen.add(src)
        rc, vals = ref[src]
        check(r[0] == rc, "row %d: category %r, per-category %r" % (i, r[0], rc))
        for c in pcols:
            v = None if blank(r[c]) else r[c]
            check(v == vals.get(keys[c]), "row %d %s (%s > %s): %r, per-category %r" % (i, get_column_letter(c + 1), keys[c][0], keys[c][1], v, vals.get(keys[c])))
            compared += 1
        # key columns
        kv = {}
        for c, prop in ((1, "Family"), (2, "Type")):
            v = None if blank(r[c]) else r[c]
            # the element's own tabs only (Element, then Revit Type); never a referenced object's tab
            exp_v = next((vals[(t, prop)] for t in OWN_TABS if (t, prop) in vals), None)
            check(v == exp_v, "row %d %s: %r, own tabs give %r" % (i, prop, v, exp_v))
            kv[prop] = "" if v is None else str(v).strip()
        for c, prop, kind in ((3, "Length", "length"), (4, "Area", "area"), (5, "Volume", "volume")):
            v = None if blank(r[c]) else r[c]
            text = vals.get((PRIMARY, prop))
            si = to_si(text, kind, bare_feet)
            if text is None:
                check(v is None, "row %d %s: %r without an Element-tab value" % (i, prop, v))
            elif si is None:
                kept_text += 1
                check(v == text, "row %d %s: %r, panel text %r not a quantity here" % (i, prop, v, text))
            else:
                check(isinstance(v, (int, float)) and abs(v - si) <= 1e-9 * max(1.0, abs(si)), "row %d %s: %r, panel %r -> %r" % (i, prop, v, text, si))
            kv[prop] = v if isinstance(v, (int, float)) else None
        # detail, re-derived from the Method sheet rule (blank cells are not written, so a blank Element value looks absent here)
        detail, ambiguous = "", False
        for p in detail_params:
            x = next((str(vals[(t, p)]).strip() for t in OWN_TABS if (t, p) in vals and str(vals[(t, p)]).strip()), "")
            if x:
                detail = x
                break
        elem.append(dict(row=i, src=src, cat=rc, fam=kv["Family"], type=kv["Type"], L=kv["Length"], A=kv["Area"], V=kv["Volume"],
                         code=r[-2], detail=detail, ambiguous=ambiguous))
    check(seen == set(ref), "%d reference element(s) not on All Elements" % len(set(ref) - seen))
    print("All Elements: %d rows, %d parameter cells compared with the per-category workbook, %d columns, %d quantity text(s) not parsed"
          % (len(data), compared, n, kept_text))

    # ---------------------------------------------------------------- 3. BOQ regrouped here
    boq = rows_of(one, "BOQ")
    check(boq[2][:13] == ["Code", "Category", "Family", "Type", "Size / Detail", "Elements", "Length (m)", "Area (m²)", "Volume (m³)",
                          "BOQ Qty", "Unit", "Measured", "Note"], "BOQ header %s" % boq[2][:13])
    lines, blocks, cur = [], [], None
    grand, unit_rows = None, {}
    for k, r in enumerate(boq[3:], start=4):
        r = pad(r, 13)
        if not blank(r[0]):
            lines.append((k, r))
            if cur is None:
                cur = []
            cur.append((k, r))
        elif str(r[2] or "").startswith("Subtotal - "):
            blocks.append((cur or [], k, r))
            cur = None
        elif r[1] == "Grand total":
            grand = (k, r)
        elif str(r[1] or "").startswith("Total BOQ Qty in "):
            unit_rows[r[1][len("Total BOQ Qty in "):]] = (k, r)
    check(cur is None, "BOQ: lines after the last subtotal")
    by_code = defaultdict(list)
    for e in elem:
        by_code[e["code"]].append(e)
    line_of = {}
    exp = {}                         # code -> expected values
    for k, r in lines:
        code = r[0]
        members = by_code.get(code, [])
        check(members, "BOQ row %d: code %s on no element" % (k, code))
        line_of[code] = k
        keyset = {(e["cat"], e["fam"], e["type"]) for e in members}
        check(len(keyset) == 1 and keyset == {(r[1], "" if blank(r[2]) else r[2], "" if blank(r[3]) else r[3])},
              "BOQ row %d: line %r / %r / %r, its elements %s" % (k, r[1], r[2], r[3], sorted(keyset)[:3]))
        d = "" if blank(r[4]) else r[4]
        for e in members:
            ok = (d in e["detail"]) if e["ambiguous"] else d == e["detail"]
            check(ok, "BOQ row %d: detail %r, element row %d detail %r" % (k, d, e["row"], e["detail"]))
        unit = unit_of_cat.get(str(r[1]).lower(), "pcs")
        q = {"m": "L", "m²": "A", "m³": "V"}.get(unit)
        L = sum(e["L"] for e in members if e["L"] is not None)
        A = sum(e["A"] for e in members if e["A"] is not None)
        V = sum(e["V"] for e in members if e["V"] is not None)
        meas = len(members) if q is None else sum(1 for e in members if e[q] is not None)
        qty = len(members) if q is None else round2({"L": L, "A": A, "V": V}[q])
        missing = len(members) - meas
        qname = {"L": "Length", "A": "Area", "V": "Volume"}.get(q)
        note = "" if q is None or missing == 0 else "%d element(s) without %s - not in the quantity" % (missing, qname)
        exp[code] = dict(F=len(members), G=L, H=A, I=V, J=qty, K=unit, L=meas, M=note, cat=r[1])
        got = dict(F=r[5], G=r[6], H=r[7], I=r[8], J=r[9], K=r[10], L=r[11], M="" if blank(r[12]) else r[12])
        for c in "FGHIJKLM":
            ev, gv = exp[code][c], got[c]
            ok = abs((gv or 0) - ev) <= 1e-6 if isinstance(ev, float) else gv == ev
            check(ok, "BOQ row %d %s (%s): %r, recomputed %r" % (k, c, code, gv, ev))
    # one line per group, every group a line
    groups_seen = defaultdict(set)
    for e in elem:
        d = tuple(e["detail"]) if e["ambiguous"] else e["detail"]
        groups_seen[(e["cat"], e["fam"], e["type"], d)].add(e["code"])
    check(all(len(v) == 1 for v in groups_seen.values()), "a Category + Family + Type + Detail group with more than one code")
    check(len({next(iter(v)) for v in groups_seen.values()}) == len(lines) == len(by_code),
          "groups %d, BOQ lines %d, codes on elements %d" % (len(groups_seen), len(lines), len(by_code)))
    # order and codes
    keyed = [(nat(r[1]), nat("" if blank(r[2]) else r[2]), nat("" if blank(r[3]) else r[3]), nat("" if blank(r[4]) else r[4])) for _, r in lines]
    check(keyed == sorted(keyed), "BOQ lines not in natural Category / Family / Type / Detail order")
    prefixes = {}
    for blk, k, r in blocks:
        cats = {x[1][1] for x in blk}
        check(len(cats) == 1 and cats == {r[1]}, "BOQ subtotal row %d: block categories %s, subtotal %r" % (k, cats, r[1]))
        pre = set()
        for seq, (kk, rr) in enumerate(blk, start=1):
            m = re.fullmatch(r"([A-Z0-9]+?)(\d{4})", str(rr[0]))
            check(m and int(m.group(2)) == seq, "BOQ row %d: code %r, expected number %04d" % (kk, rr[0], seq))
            if m:
                pre.add(m.group(1))
        check(len(pre) == 1, "BOQ block %r: prefixes %s" % (r[1], pre))
        prefixes[r[1]] = next(iter(pre)) if pre else None
        codes = [x[1][0] for x in blk]
        sums = {c: sum(exp[x][c] for x in codes) for c in "FGHIJL"}
        check(r[2] == "Subtotal - %s line(s)" % format(len(blk), ","), "BOQ row %d: %r" % (k, r[2]))
        check(r[10] == exp[codes[0]]["K"], "BOQ row %d: subtotal unit %r" % (k, r[10]))
        for j, c in zip((5, 6, 7, 8, 9, 11), "FGHIJL"):
            check(abs((r[j] or 0) - sums[c]) <= 1e-6, "BOQ subtotal row %d %s: %r, recomputed %r" % (k, c, r[j], sums[c]))
    check(len(set(prefixes.values())) == len(prefixes), "BOQ code prefixes not unique per category %s" % prefixes)
    ncat = len(blocks)
    if check(grand is not None, "BOQ: no grand total row"):
        k, r = grand
        check(r[2] == "%s line(s) in %d %s" % (format(len(lines), ","), ncat, "category" if ncat == 1 else "categories"), "grand total C %r" % r[2])
        for j, c in zip((5, 6, 7, 8, 11), "FGHIL"):
            s = sum(x[c] for x in exp.values())
            check(abs((r[j] or 0) - s) <= 1e-6, "grand total %s: %r, recomputed %r" % (c, r[j], s))
    units_present = [u for u in ("pcs", "m", "m²", "m³") if any(x["K"] == u for x in exp.values())]
    check(list(unit_rows) == units_present, "per-unit total rows %s, expected %s" % (list(unit_rows), units_present))
    for u, (k, r) in unit_rows.items():
        s = sum(x["J"] for x in exp.values() if x["K"] == u)
        check(abs((r[9] or 0) - s) <= 1e-6 and r[10] == u, "total in %s: %r, recomputed %r" % (u, r[9], s))
    unmeasured = sum(1 for x in exp.values() if x["M"])
    print("BOQ: %d lines in %d categories regrouped and recomputed; %d line(s) with unmeasured elements; totals per unit %s" % (
        len(lines), ncat, unmeasured, {u: round(sum(x["J"] for x in exp.values() if x["K"] == u), 2) for u in units_present}))

    # ---- row order on All Elements: BOQ order, then Source Row #
    line_rank = {code: i for i, (_, r) in enumerate(lines) for code in [r[0]]}
    rk = [(line_rank.get(e["code"], -1), e["src"]) for e in elem]
    check(rk == sorted(rk), "All Elements rows not in BOQ order then Source Row #")

    # ---------------------------------------------------------------- 4. Checks and Summary
    def results(wb):
        return [(r[0], r[3]) for r in wb["Checks"].iter_rows(values_only=True) if len(r) > 3 and r[3] in ("PASS", "FAIL", "REVIEW")]
    res = results(one)
    ref_res = dict(results(cat))
    per_cat = defaultdict(int)
    for e in elem:
        per_cat[e["cat"]] += 1
    for label, v in res:
        if label in ref_res:
            check(v == ref_res[label], "Checks %r: %s, per-category workbook %s" % (label, v, ref_res[label]))
        elif label.startswith("BOQ lines in m / m² / m³"):
            check(v == ("REVIEW" if unmeasured else "PASS"), "Checks %r: %s with %d unmeasured line(s)" % (label, v, unmeasured))
        elif label.startswith("Element-tab Length / Area / Volume whose text"):
            check(v == ("REVIEW" if kept_text else "PASS"), "Checks %r: %s with %d text value(s)" % (label, v, kept_text))
        else:
            check(v == "PASS", "Checks %r: %s" % (label, v))
    rows = rows_of(one, "Checks")
    for r in rows:
        r = pad(r, 4)
        if r[0] in per_cat:
            check(r[1] == per_cat[r[0]] == r[2], "Checks %r: %r / %r, oracle %d" % (r[0], r[1], r[2], per_cat[r[0]]))
    labels = [l for l, _ in res]
    for needed in ("Every element is on exactly one BOQ line (elements)", "TOTAL (all categories)"):
        check(any(l == needed for l in labels), "Checks: no %r row" % needed)
    worst = "FAIL" if any(v == "FAIL" for _, v in res) else "REVIEW" if any(v == "REVIEW" for _, v in res) else "PASS"
    overall = next((r[1] for r in rows_of(one, "Summary") if r and r[0] == "Checks - overall result"), None)
    check(overall == worst, "Summary overall %r, Checks give %r" % (overall, worst))
    print("Checks: %d results %s, overall %s" % (len(res), dict((v, [x for _, x in res].count(v)) for v in set(x for _, x in res)), overall))

    # ---- categories never exported (Center Line, any case): none on the sheet; Summary, Checks and the expectation agree
    norm = lambda c: " ".join(str(c or "").split()).lower()
    check(not any(norm(e["cat"]) == EXCLUDED for e in elem), "All Elements still has Center Line rows")
    summ = {r[0]: r[1] for r in rows_of(one, "Summary") if r and len(r) > 1 and r[0]}
    left_key = next((k for k in summ if str(k).startswith("Left out - categories never exported")), None)
    left = summ.get(left_key) if left_key else None
    read = summ.get("Total elements read successfully")
    check(left is not None and read is not None and read - left == len(data), "Summary: read %r - left out %r != %d rows" % (read, left, len(data)))
    of_which = {str(r[0]).split("'")[1]: r[1] for r in rows if r and str(r[0] or "").startswith("  of which left out: '")}
    check(sum(of_which.values()) == (left or 0), "Checks left-out rows %s, Summary %r" % (of_which, left))
    if expect_left is not None:
        check(of_which == expect_left, "left out %s, expected %s" % (of_which, expect_left))
    print("Left out: %s (Summary %r)" % (of_which, left))

    # ---------------------------------------------------------------- 5. Parameter Index
    idx = rows_of(one, "Parameter Index")
    check(idx[2][:8] == ["Category", "Tab", "Parameter", "Column", "Elements with a value", "Elements on the sheet", "Filled (%)", "Coverage"],
          "index header %s" % idx[2][:8])
    listed = set()
    for k, r in enumerate(idx[3:], start=4):
        ci = column_index_from_string(r[3]) - 1
        listed.add(ci)
        tab_exp = "Key parameters" if 1 <= ci <= 5 else keys[ci][0]
        check((r[1], r[2]) == (tab_exp, hdr[ci]), "index row %d: %s is %r > %r, index %r > %r" % (k, r[3], tab_exp, hdr[ci], r[1], r[2]))
        filled = sum(1 for d in data if not blank(d[ci]))
        check(r[4] == filled and r[5] == len(data), "index row %d: %r / %r, recount %d / %d" % (k, r[4], r[5], filled, len(data)))
        check(r[7] == ("Empty" if filled == 0 else "Full" if filled == len(data) else "Partial"), "index row %d: coverage %r" % (k, r[7]))
    check(listed == set(range(1, n - 2)), "index lists %d columns, the sheet has %d" % (len(listed), n - 3))

    # ---------------------------------------------------------------- layout from the XML
    z = zipfile.ZipFile(one_path)
    wbx = z.read("xl/workbook.xml").decode()
    rels = z.read("xl/_rels/workbook.xml.rels").decode()
    target = dict(re.findall(r'Id="([^"]+)"[^>]*Target="([^"]+)"', rels))
    part = {nm.replace("&amp;", "&"): "xl/" + target[rid] for nm, rid in re.findall(r'<sheet name="([^"]+)" sheetId="\d+" r:id="([^"]+)"', wbx)}
    styles = z.read("xl/styles.xml").decode()
    check(set(re.findall(r'<name val="([^"]+)"', styles)) == {"Tahoma"}, "fonts")
    check("FFC70D19" in styles, "red header fill missing")
    for nm, p in part.items():
        check("<mergeCell" not in z.read(p).decode(), "%s: merged cells" % nm)
    x = z.read(part["All Elements"]).decode()
    last = 4 + len(data)
    check('xSplit="3"' in x and 'ySplit="4"' in x, "All Elements: Category, Family, Type and the header not frozen")
    check('sqref="A5:%s%d"><cfRule type="expression"' % (get_column_letter(n), last) in x and "<formula>MOD(ROW(),2)=0</formula>" in x, "All Elements: zebra rule")
    check("<formula>ROW()&gt;0</formula>" in x and 'numberStoredAsText="1"' in x, "All Elements: grid rule / number-stored-as-text")
    bad_h = [rr for rr, attrs in re.findall(r'<row r="(\d+)"([^>]*)>', x) if int(rr) >= 5 and 'ht="18" customHeight="1"' not in attrs]
    check(not bad_h, "All Elements: %d data row(s) without the 18 pt height" % len(bad_h))
    x = z.read(part["BOQ"]).decode()
    check('ySplit="3"' in x, "BOQ: header not frozen")
    last_line = blocks[-1][1] if blocks else 3
    check('<autoFilter ref="A3:M%d"' % last_line in x, "BOQ: AutoFilter not A3:M%d" % last_line)
    lv = {}
    for rr, attrs in re.findall(r'<row r="(\d+)"([^>]*)>', x):
        m = re.search(r'outlineLevel="(\d)"', attrs)
        lv[rr] = m.group(1) if m else None
    line_rows = {k for k, _ in lines}
    bad = [k for k in line_rows if lv.get(str(k)) != "1"] + [k for _, k, _ in blocks if lv.get(str(k))]
    check(not bad, "BOQ outline: %d row(s) with the wrong level, e.g. %s" % (len(bad), bad[:3]))
    xc = z.read(part["Checks"]).decode()
    n_exact = xc.count("SUMPRODUCT(--EXACT(")
    check(n_exact == len(per_cat), "Checks: %d case-sensitive (EXACT) category counts, %d categories" % (n_exact, len(per_cat)))
    fm = re.findall(r'<c r="F(\d+)"[^>]*><f>([^<]*)</f>', x)
    check(any("COUNTIF('All Elements'!" in f for _, f in fm), "BOQ: Elements are not COUNTIF formulas on All Elements")

    # ---------------------------------------------------------------- 6. LibreOffice recalculation
    if lo_path:
        lo = openpyxl.load_workbook(lo_path, read_only=True, data_only=True)
        res2 = results(lo)
        check(res2 == res, "LibreOffice Checks differ: %s" % [(a, b) for a, b in zip(res, res2) if a != b][:4])
        lb = rows_of(lo, "BOQ")
        n_cells = 0
        for k, r in lines:
            r2 = pad(lb[k - 1], 13)
            e = exp[r[0]]
            for j, c in zip(range(5, 13), "FGHIJKLM"):
                ev, gv = e[c], r2[j]
                if c == "M" and blank(gv):
                    gv = ""
                ok = abs((gv or 0) - ev) <= 1e-6 if isinstance(ev, (int, float)) and not isinstance(ev, bool) else gv == ev
                check(ok, "LibreOffice BOQ row %d %s: %r, oracle %r" % (k, c, gv, ev))
                n_cells += 1
        for blk, k, r in blocks:
            r2 = pad(lb[k - 1], 13)
            for j in (5, 6, 7, 8, 9, 11):
                check(abs((r2[j] or 0) - (r[j] or 0)) <= 1e-6, "LibreOffice subtotal row %d col %d: %r vs %r" % (k, j + 1, r2[j], r[j]))
                n_cells += 1
        for k, r in [grand] + list(unit_rows.values()):
            r2 = pad(lb[k - 1], 13)
            for j in (5, 6, 7, 8, 9, 11):
                if isinstance(r[j], (int, float)):
                    check(abs((r2[j] or 0) - r[j]) <= 1e-6, "LibreOffice total row %d col %d: %r vs %r" % (k, j + 1, r2[j], r[j]))
                    n_cells += 1
        print("LibreOffice recalculation: %d Checks results, %d BOQ formula cells recomputed and compared" % (len(res2), n_cells))

    for f in fails[:40]:
        print("FAIL", f)
    print("RESULT", "PASS" if not fails else "FAIL (%d)" % len(fails))
    return 0 if not fails else 1


if __name__ == "__main__":
    sys.exit(main())
