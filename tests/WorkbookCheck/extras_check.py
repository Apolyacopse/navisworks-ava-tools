#!/usr/bin/env python3
"""
Independent check of the extra sheets (Type Catalogue, Value Counts, Data Quality, AVA Position) - the expected content is
recomputed here from the fixture itself, no plugin code.
Usage: extras_check.py <fixture.tsv[.gz]> <workbook.xlsx written with --catalogue --counts --quality --position> [recalculated.xlsx]
"""
import gzip, io, re, struct, sys, zipfile, zlib
from collections import Counter, OrderedDict, defaultdict
import openpyxl

fails = 0


def check(ok, what):
    global fails
    print(("PASS " if ok else "FAIL ") + what)
    if not ok:
        fails += 1


def un(s):
    return s.replace("\\n", "\n").replace("\\t", "\t").replace("\\\\", "\\")


def load(path):
    f = gzip.open(path, "rt", encoding="utf-8") if path.endswith(".gz") else open(path, encoding="utf-8")
    els = []
    for line in f:
        p = [un(x) for x in line.rstrip("\r\n").split("\t")]
        if p[0] == "E":
            els.append((int(p[1]), []))
        elif p[0] == "S":
            els[-1][1].append((p[1], []))
        elif p[0] == "P":
            els[-1][1][-1][1].append((p[1], p[2]))
    return els


def get(e, tab, name):
    for t, props in e[1]:
        if t.strip().lower() == tab.lower():
            for n, v in props:
                if n.strip().lower() == name.lower() and v.strip():
                    return v
    return None


def category(e):
    v = get(e, "Element", "Category") or get(e, "Category", "Name")
    if v is None:
        for t, props in e[1]:
            for n, x in props:
                if n.strip().lower() == "category" and x.strip():
                    return x.strip(), True
        return "Unclassified", False
    return v.strip(), True


fixture, path = sys.argv[1], sys.argv[2]
els = load(fixture)
pos = {}
for i, e in enumerate(els):                       # the boxes the fixture runner makes up: every 50th on top of the one before
    k = i - 1 if i % 50 == 49 else i
    x, y = 650000 + k % 300 * 3.0, 4623000 + k // 300 * 3.0
    pos[e[0]] = (x, y)
    e[1].append(("AVA Position", [("Centre X (m)", "%.3f" % (x + .25)), ("Centre Y (m)", "%.3f" % (y + .2)), ("Centre Z (m)", "470.150"),
                                  ("Size X (m)", "0.500"), ("Size Y (m)", "0.400"), ("Size Z (m)", "0.300"), ("Bottom Z (m)", "470.000")]))
cat = {}
known = {}
for e in els:
    cat[e[0]], known[e[0]] = category(e)
kept = [e for e in els if " ".join(cat[e[0]].split()).lower() != "center line"]
fam = {e[0]: (get(e, "Element", "Family") or get(e, "Revit Type", "Family") or "").strip() for e in kept}
typ = {e[0]: (get(e, "Element", "Type") or get(e, "Revit Type", "Type") or "").strip() for e in kept}

wb = openpyxl.load_workbook(path, read_only=False, data_only=True)
one = "All Elements" in wb.sheetnames
print("sheets:", wb.sheetnames)
i = wb.sheetnames.index("Parameter Index")
check(wb.sheetnames[i:] == ["Parameter Index", "Type Catalogue", "Value Counts", "Data Quality", "Checks", "Method & Assumptions"], "sheet order")
for n in ("Type Catalogue", "Value Counts", "Data Quality"):
    check(not wb[n].merged_cells.ranges, n + ": no merged cells")
    check(wb[n].auto_filter.ref is not None and wb[n].freeze_panes is not None, n + ": filter and frozen header")

# ---- Type Catalogue
want = defaultdict(list)
for e in kept:
    want[(cat[e[0]], fam[e[0]], typ[e[0]])].append(e[0])
ws = wb["Type Catalogue"]
got = OrderedDict()
form = openpyxl.load_workbook(path)["Type Catalogue"]
rows = list(ws.iter_rows(min_row=4, max_col=11, values_only=True))
for r in rows:
    got[(r[1], r[2] or "", r[3] or "")] = r
check({k: len(v) for k, v in want.items()} == {k: v[4] for k, v in got.items()} and len(got) == len(rows), "Type Catalogue: every type once with its elements (%d types, %d elements)" % (len(want), len(kept)))
bad = 0
cache = {}
for n, r in enumerate(rows):
    f = form.cell(4 + n, 10).value
    m = re.match(r'=HYPERLINK\("#\'(.*)\'!A(\d+)"', f or "")
    if not m:
        bad += 1
        continue
    sheet, row = m[1].replace("''", "'"), int(m[2])
    if sheet not in cache:
        s = wb[sheet]
        hdr = [c.value for c in s[4]]
        src = hdr.index("Source Row #")
        cache[sheet] = {5 + j: v[0] for j, v in enumerate(s.iter_rows(min_row=5, min_col=src + 1, max_col=src + 1, values_only=True))}
    mine = set(want[(r[1], r[2] or "", r[3] or "")])
    at = cache[sheet]
    if at.get(row) not in mine or min(k for k, v in at.items() if v in mine) != row:
        bad += 1
check(bad == 0, "Type Catalogue: every link goes to the type's first row (%d wrong)" % bad)

z = zipfile.ZipFile(path)
wbx, relx = z.read("xl/workbook.xml").decode(), z.read("xl/_rels/workbook.xml.rels").decode()
rid = re.search(r'name="Type Catalogue"[^>]*r:id="([^"]+)"', wbx)[1]
part = re.search(r'Id="%s"[^>]*Target="worksheets/sheet(\d+)\.xml"' % rid, relx)[1]
dr = z.read("xl/drawings/drawing%s.xml" % part).decode()
drr = dict(re.findall(r'Id="(rId\d+)"[^>]*Target="\.\./media/([^"]+)"', z.read("xl/drawings/_rels/drawing%s.xml.rels" % part).decode()))
anchors = re.findall(r"<xdr:twoCellAnchor.*?</xdr:twoCellAnchor>", dr)
ok = True
prow = set()
for a in anchors:
    c = [int(v) for v in re.findall(r"<xdr:col>(\d+)", a)]
    r = [int(v) for v in re.findall(r"<xdr:row>(\d+)", a)]
    off = [int(v) for v in re.findall(r"Off>(\d+)", a)]
    ok &= c == [0, 0] and r[0] == r[1] and off[3] <= ws.row_dimensions[r[0] + 1].height * 12700
    prow.add(r[0] + 1)
    png = z.read("xl/media/" + drr[re.search(r'r:embed="(rId\d+)"', a)[1]])
    w, h = struct.unpack(">II", png[16:24])
    dat, p = b"", 8
    while p < len(png):
        ln = struct.unpack(">I", png[p:p + 4])[0]
        ok &= zlib.crc32(png[p + 4:p + 8 + ln]) == struct.unpack(">I", png[p + 8 + ln:p + 12 + ln])[0]
        if png[p + 4:p + 8] == b"IDAT":
            dat += png[p + 8:p + 8 + ln]
        p += 12 + ln
    ok &= (w, h) == (400, 300) and len(zlib.decompress(dat)) == 300 * 1201
check(ok and len(prow) == len(anchors), "Type Catalogue: %d pictures, each inside its own cell in column A, every PNG valid" % len(anchors))
nop = {4 + n for n, r in enumerate(rows) if r[0] == "No picture"}
check(prow | nop == set(range(4, 4 + len(rows))) and not prow & nop and all(rows[r - 4][10] for r in nop), "Type Catalogue: a row has a picture, or 'No picture' and a reason (%d)" % len(nop))

# ---- Value Counts
exp = {}
for c in set(cat[e[0]] for e in kept):
    vals = defaultdict(Counter)
    for e in kept:
        if cat[e[0]] != c:
            continue
        occ = Counter()
        for t, props in e[1]:
            for n, v in props:
                occ[(t, n)] += 1
                k = occ[(t, n)]
                if v.strip():
                    vals[(t, n if k == 1 else "%s #%d" % (n, k))][v] += 1
    for (t, n), cn in vals.items():
        if len(cn) <= 50 and sum(cn.values()) > len(cn):
            for v, k in cn.items():
                exp[(c, t, n, v)] = (k, sum(cn.values()))
norm = lambda s: re.sub(r"\r\n?", "\n", s or "")
gotv = {(r[0], r[1] or "", r[2] or "", norm(r[3])): (r[4], r[5]) for r in wb["Value Counts"].iter_rows(min_row=4, max_col=7, values_only=True)}
check(gotv == {(a, b, c, norm(d)): v for (a, b, c, d), v in exp.items()}, "Value Counts: %d values recounted from the fixture" % len(exp))

# ---- Data Quality (the rules that need no quantity parsing are recomputed; ids and rows too)
q = defaultdict(list)
for r in wb["Data Quality"].iter_rows(min_row=4, max_col=8, values_only=True):
    q[r[0]].append(r)


def groups(key):
    g = defaultdict(list)
    for e in kept:
        k = key(e)
        if k is not None:
            g[k].append(e[0])
    return g


def same(rule, g, least, col):
    w = {tuple(k): len(v) for k, v in g.items() if len(v) >= least}
    h = {tuple((r[c] or "") for c in col): r[5] for r in q[rule]}
    firsts = {tuple(k): ", ".join(str(v) for v in vs[:20]) + (", ..." if len(vs) > 20 else "") for k, vs in g.items() if len(vs) >= least}
    f2 = {tuple((r[c] or "") for c in col): r[7] for r in q[rule]}
    check(w == h and firsts == f2, "Data Quality: %s: %d finding(s)" % (rule, len(w)))


T = lambda e: (cat[e[0]], fam[e[0]], typ[e[0]])
val = lambda e, n: (get(e, "Element", n) or "").strip() or None
same("Same IfcGUID on several elements", groups(lambda e: (val(e, "IfcGUID"),) if val(e, "IfcGUID") else None), 2, (4,))
same("Same Mark on several elements", groups(lambda e: (cat[e[0]], val(e, "Mark")) if val(e, "Mark") else None), 2, (1, 4))
same("Same type at the same place (possible duplicate)",
     groups(lambda e: T(e) + ("%.3f, %.3f, 470.000, %.3f, %.3f, 470.300" % (pos[e[0]][0], pos[e[0]][1], pos[e[0]][0] + .5, pos[e[0]][1] + .4),)), 2, (1, 2, 3, 4))
same("No Family and no Type", groups(lambda e: (cat[e[0]],) if not fam[e[0]] and not typ[e[0]] else None), 1, (1,))
same("No category", groups(lambda e: (cat[e[0]],) if not known[e[0]] else None), 1, (1,))
print("other findings:", {k: len(v) for k, v in q.items() if k.startswith(("No quantity", "Length", "Demol"))})

# ---- Checks: nothing fails, also after a recalculation by another program
for p in sys.argv[2:4]:
    c = openpyxl.load_workbook(p, data_only=True)
    res = Counter(v for row in c["Checks"].iter_rows(min_row=4, min_col=2, max_col=8, values_only=True) for v in row if v in ("PASS", "FAIL", "REVIEW", "INFO"))
    lab = [row[3] for row in c["Checks"].iter_rows(min_row=4, max_col=4, values_only=True) if row[0] and ("Type Catalogue: elements" in str(row[0]) or "Value Counts" in str(row[0]))]
    check(lab == ["PASS", "PASS"], "%s: the two live checks of the extra sheets PASS (all results: %s)" % (p.split("/")[-1], dict(res)))
print("RESULT " + ("PASS" if fails == 0 else "FAIL (%d)" % fails))
sys.exit(1 if fails else 0)
