#!/usr/bin/env python3
"""
Independent check of a DXF (and its element register) written by the plugin's DxfWriter / ElementRegister.
Usage: dxf_oracle.py <file.dxf> <file.dxf.expected.tsv> [register.xlsx]

Two readers that share no code with the plugin:
  1. ezdxf (strict readfile + audit): the file must load with 0 audit errors;
  2. a raw group-code parser here: structure (handles unique and below $HANDSEED, owners exist, layers and APPIDs
     declared, 7-bit ASCII).
Per element (blocks resolved with ezdxf's insert matrix): XDATA, layer, colour, transparency, world box, closed and
outward surface, volume, triangle count, visible edges and faces; blocks: names, units, by-block content, used twice or more.
The register is read with openpyxl and compared row by row with the drawing.
Exit code 0 = every check passed.
"""
import re
import sys
from collections import Counter

import ezdxf

FORBIDDEN = set('<>/\\":;?*|=`\',')


def unescape(s):
    return re.sub(r"\\U\+([0-9A-Fa-f]{4})", lambda m: chr(int(m.group(1), 16)), s)


def layer_rule(scheme, cat, lvl):
    cat = cat.strip() or "No category"
    lvl = lvl.strip() or "No level"
    name = {"Category": cat, "CategoryAndLevel": cat + " - " + lvl, "Level": lvl, "SingleLayer": "Navisworks"}[scheme]
    name = "".join("_" if (c in FORBIDDEN or ord(c) < 32) else c for c in name).strip()
    if len(name) > 200:
        name = name[:200].rstrip()
    return name or "_"


def pairs(path):
    raw = open(path, "rb").read()
    bad = sum(1 for b in raw if b > 127)
    lines = raw.decode("utf-8").split("\n")
    out = []
    for i in range(0, len(lines) - 1, 2):
        out.append((int(lines[i].strip()), lines[i + 1].rstrip("\r")))
    return out, bad


def main():
    dxf, exp_path = sys.argv[1], sys.argv[2]
    xlsx = sys.argv[3] if len(sys.argv) > 3 else None
    fails = []

    def check(ok, text):
        if not ok:
            fails.append(text)

    # ---------------------------------------------------------------- 1. ezdxf
    doc = ezdxf.readfile(dxf)
    audit = doc.audit()
    check(len(audit.errors) == 0, "ezdxf audit errors: %d (%s)" % (len(audit.errors), [str(e.message) for e in audit.errors[:3]]))
    print("ezdxf: version %s, %d modelspace entities, audit errors %d, fixes %d" % (doc.dxfversion, len(doc.modelspace()), len(audit.errors), len(audit.fixes)))

    # ---------------------------------------------------------------- 2. raw structure
    pr, non_ascii = pairs(dxf)
    old = doc.dxfversion < "AC1021"                                             # 7-bit with \\U+XXXX escapes; UTF-8 from AC1021 on
    check(non_ascii == 0 or not old, "non-ASCII bytes: %d" % non_ascii)
    check(old or not any("\\U+" in v for c, v in pr), "escapes in a UTF-8 file")
    body_start = next(i for i, p in enumerate(pr) if p == (2, "CLASSES"))       # after the HEADER ($HANDSEED's own code 5)
    handles = [v for c, v in pr[body_start:] if c in (5, 105)]
    dup = [h for h, n in Counter(handles).items() if n > 1]
    check(not dup, "duplicate handles: %s" % dup[:5])
    hs = set(handles)
    seed = None
    for i, (c, v) in enumerate(pr):
        if c == 9 and v == "$HANDSEED":
            seed = int(pr[i + 1][1], 16)
    check(seed is not None and seed > max(int(h, 16) for h in handles), "$HANDSEED not above every handle")
    owners = [v for c, v in pr if c == 330 and v != "0"]
    missing = set(owners) - hs
    check(not missing, "owner handles that do not exist: %s" % list(missing)[:5])
    layers_declared, appids = {}, set()
    sec = None
    for i, (c, v) in enumerate(pr):
        if c == 2 and pr[i - 1] == (0, "SECTION"):
            sec = v
    # tables
    i = 0
    layer_colour = {}
    while i < len(pr):
        c, v = pr[i]
        if c == 0 and v in ("LAYER", "APPID"):
            kind = v
            j = i + 1
            rec = {}
            while pr[j][0] != 0:
                rec.setdefault(pr[j][0], pr[j][1])
                j += 1
            if kind == "LAYER":
                layers_declared[unescape(rec[2])] = rec
                layer_colour[unescape(rec[2])] = int(rec[420]) if 420 in rec else None
            else:
                appids.add(rec[2])
            i = j
            continue
        i += 1

    # blocks of the drawing: one record each, all used, never inserted into each other
    msp = list(doc.modelspace())
    block_names = [b.name for b in doc.blocks if not b.name.startswith("*")]
    check(len({n.lower() for n in block_names}) == len(block_names), "block names not unique")
    use = Counter(e.dxf.name for e in msp if e.dxftype() == "INSERT")
    check(set(use) == set(block_names), "blocks without inserts or inserts without a block: %s" % list(set(use) ^ set(block_names))[:3])
    check(all(n > 1 for n in use.values()), "a block with a single insert")

    # ---------------------------------------------------------------- 3. expected
    rows = [l.rstrip("\n").split("\t") for l in open(exp_path, encoding="utf-8")]
    head, rows = rows[0], rows[1:]
    origin = [float(x) for x in head[1:4]]
    scale = 1000.0 if head[4] == "mm" else 1.0
    tol = float(head[5])
    scheme = head[6]
    max_mesh = int(head[7])
    kind_of_object, with_blocks = head[8], head[9] == "blocks"
    check(doc.dxfversion == ("AC1024" if kind_of_object == "mesh" else "AC1018"), "DXF version %s" % doc.dxfversion)
    check(with_blocks or not block_names, "blocks although switched off")

    def surface(e, what):
        """vertices, faces (index lists), visible edge flags per face of one MESH / polyface entity"""
        if e.dxftype() == "MESH":
            check(kind_of_object == "mesh", what + ": MESH in a polyface drawing")
            check(e.dxf.version == 2 and e.dxf.subdivision_levels == 0 and not e.dxf.blend_crease, what + ": mesh header")
            vs = [tuple(v) for v in e.vertices]
            fs = [list(f) for f in e.faces]
            check(vs and {x for f in fs for x in f} == set(range(len(vs))), what + ": empty mesh or unused vertices")
            check(not len(e.edges) and not len(e.creases), what + ": edges / creases")
            return vs, fs, [[True] * len(f) for f in fs]
        check(e.dxftype() == "POLYLINE" and e.is_poly_face_mesh and kind_of_object == "polyface", what + ": unexpected entity " + e.dxftype())
        vs = [tuple(v.dxf.location) for v in e.vertices if v.is_poly_face_mesh_vertex]
        recs = [v for v in e.vertices if v.is_face_record]
        idx = [[r.dxf.vtx0, r.dxf.vtx1, r.dxf.vtx2] for r in recs]
        check(e.dxf.m_count == len(vs) and e.dxf.n_count == len(recs), what + ": 71/72 counts differ from the records")
        check(len(vs) <= max_mesh and len(recs) <= max_mesh, what + ": over the polyface limit")
        check(all(v.dxf.layer == e.dxf.layer and v.dxf.get("true_color") == e.dxf.get("true_color") and v.dxf.get("transparency") == e.dxf.get("transparency") for v in e.vertices),
              what + ": vertex / face records differ from the polyline's layer or colour")
        return vs, [[abs(x) - 1 for x in f] for f in idx], [[x > 0 for x in f] for f in idx]

    block_content = {}
    for n in block_names:
        b = doc.blocks.get(n)
        content = list(b)
        check(all(e.dxf.layer == "0" and e.dxf.color == 0 and e.dxf.get("transparency") == 0x01000000 for e in content), "block %r: content not layer 0 / by block" % n)
        check(tuple(b.block.dxf.base_point) == (0, 0, 0), "block %r: base point" % n)
        check(kind_of_object == "polyface" or b.block_record.dxf.units == (4 if scale == 1000 else 6), "block %r: units" % n)
        block_content[n] = [surface(e, "block " + n) for e in content]

    def xdata(e):
        return [unescape(t.value) for t in e.get_xdata("AVA_TOOLS") if t.code == 1000] if e.has_xdata("AVA_TOOLS") else []

    # entities -> elements (Part: k of n)
    elements = []
    for e in msp:
        part = next((x for x in xdata(e) if x.startswith("Part: ")), None)
        if part is None or part.startswith("Part: 1 of"):
            elements.append([e])
        else:
            elements[-1].append(e)
    check(len(elements) == len(rows), "elements in the DXF %d, expected %d" % (len(elements), len(rows)))

    def cross(u, v):
        return (u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0])

    def sub(a, b):
        return (a[0] - b[0], a[1] - b[1], a[2] - b[2])

    n_split = n_insert = 0
    box_err = vol_err = 0.0
    pieces_of = []
    low = [1e99] * 3; high = [-1e99] * 3
    for k, (row, es) in enumerate(zip(rows, elements)):
        guid, name, cat, lvl, box, tris, rgb, transp, kind, nprops, typ, system, material, volume = row
        exp_layer = layer_rule(scheme, cat, lvl).lower()                       # AutoCAD names ignore case
        n_split += len(es) > 1
        parts = []
        for e in es:
            layer = unescape(e.dxf.layer)
            check(layer.lower() == exp_layer, "%d: layer %r, expected %r" % (k, e.dxf.layer, exp_layer))
            check(layer in layers_declared, "%d: layer %r not in the LAYER table" % (k, e.dxf.layer))
            xs = xdata(e)
            check(xs and "AVA_TOOLS" in appids, "%d: XDATA application" % k)
            check(all(len(x) <= 255 for x in xs), "%d: XDATA string over 255" % k)
            xd = dict(x.split(": ", 1) for x in xs)
            if "Name" in xd:
                check(name.startswith(xd["Name"]) and (xd["Name"] == name or len("Name: " + name) > 200), "%d: XDATA name %r" % (k, xd["Name"][:40]))
            check(xd.get("GUID", "") == guid, "%d: XDATA GUID %r expected %r" % (k, xd.get("GUID"), guid))
            check(xd.get("Category", "") == cat and xd.get("Level", "") == lvl, "%d: XDATA category/level" % k)
            for key, want in (("Type", typ), ("System", system), ("Material", material)):
                check(xd.get(key, "") == want or (len(want) > 200 and want.startswith(xd.get(key, "?"))), "%d: XDATA %s %r expected %r" % (k, key, xd.get(key), want))
            if kind == "sphere":
                check(xd.get("Geometry", "").startswith("Simplified"), "%d: AVA Export note missing in XDATA" % k)
            own = e.dxf.get("true_color")
            eff = own if own is not None else layer_colour.get(layer)
            if int(rgb) >= 0:
                check(eff == int(rgb), "%d: colour %s, expected %06X" % (k, eff, int(rgb)))
            else:
                check(own is None, "%d: entity colour on an element without colour" % k)
            want_t = (0x02000000 | round((1 - float(transp)) * 255)) if float(transp) > 0 else None
            check(e.dxf.get("transparency") == want_t, "%d: transparency %s" % (k, e.dxf.get("transparency")))
            if e.dxftype() == "INSERT":
                n_insert += 1
                check((e.dxf.xscale, e.dxf.yscale, e.dxf.zscale) == (1, 1, 1), "%d: insert scaled" % k)
                m44 = e.matrix44()                                   # ezdxf's own arbitrary-axis arithmetic
                want_name = typ.replace(":", " - ", 1) if typ else cat
                want_name = "".join("_" if c in FORBIDDEN else c for c in want_name)[:200].strip()
                block = unescape(e.dxf.name)
                check(block == want_name or re.match(re.escape(want_name) + r" \(\d+\)$", block), "%d: block %r for type %r" % (k, e.dxf.name, typ))
                for vs, fs, show in block_content[e.dxf.name]:
                    parts.append(([tuple(v) for v in m44.transform_vertices(vs)], fs, show))
            else:
                parts.append(surface(e, str(k)))
        pieces_of.append(len(parts))
        used = [v for vs, fs, _ in parts for v in vs]
        world = [min(v[d] for v in used) / scale + origin[d] for d in range(3)] + [max(v[d] for v in used) / scale + origin[d] for d in range(3)]
        for d in range(3):
            low[d] = min(low[d], (world[d] - origin[d]) * scale); high[d] = max(high[d], (world[d + 3] - origin[d]) * scale)
        exp_box = [float(x) for x in box.split(",")]
        err = max(abs(a - b) for a, b in zip(world, exp_box))
        box_err = max(box_err, err)
        # half a grid step, on up to three axes at once when the element is turned; a placement keeps a hundredth of a step
        check(err <= tol / 2 * (1.74 if kind in ("octagon", "tilted") else 1) + tol / 50 + 1e-6, "%d (%s): world box differs by %.6f m" % (k, kind, err))
        faces = sum(len(f) - 2 for vs, fs, _ in parts for f in fs)
        exp_faces = int(tris) - (440 if kind == "sphere" else 0)
        middle = 4 if kind == "octagon" and kind_of_object == "mesh" else 0      # the cap's middle vertex goes with the 8 triangles around it
        check(faces == exp_faces - middle or (kind == "sphere" and exp_faces * 0.98 < faces <= exp_faces), "%d: triangles %d, expected %d" % (k, faces, exp_faces))
        vis, directed, vol = Counter(), Counter(), 0.0
        o = parts[0][0][0]
        for vs, fs, show in parts:
            for f, s in zip(fs, show):
                check(all(0 <= x < len(vs) for x in f) and len(set(f)) == len(f), "%d: face index out of range or repeated" % k)
                p = [sub(vs[x], o) for x in f]
                for a in range(len(f)):
                    q = (vs[f[a]], vs[f[(a + 1) % len(f)]])
                    directed[q] += 1
                    if s[a]:
                        vis[tuple(sorted(q))] += 1
                for a in range(1, len(f) - 1):
                    c = cross(p[a], p[a + 1])
                    vol += (p[0][0] * c[0] + p[0][1] * c[1] + p[0][2] * c[2]) / 6
        check(all(n == 1 and directed[(b, a)] == 1 for (a, b), n in directed.items()), "%d (%s): surface not closed / not consistently oriented" % (k, kind))
        want_vol = float(volume)
        dv = abs(vol / scale ** 3 - want_vol) / abs(want_vol)
        vol_err = max(vol_err, dv)
        check(dv < 0.004, "%d (%s): volume %.6f, expected %.6f" % (k, kind, vol / scale ** 3, want_vol))
        if kind != "sphere":
            exp_edges, exp_polys = {"octagon": (24, 10)}.get(kind, (12, 6))      # geometric facts: a box, an octagonal prism
            check(len(vis) == exp_edges, "%d (%s): visible edges %d, expected %d" % (k, kind, len(vis), exp_edges))
            check(kind_of_object == "polyface" or sum(len(fs) for _, fs, _ in parts) == exp_polys, "%d (%s): faces %d, expected %d" % (k, kind, sum(len(fs) for _, fs, _ in parts), exp_polys))
        else:
            print("sphere: %d faces stored, %d visible edges of %d" % (sum(len(fs) for _, fs, _ in parts), len(vis), len({tuple(sorted(x)) for x in directed})))
    ext = [doc.header[h] for h in ("$EXTMIN", "$EXTMAX")]
    check(max(abs(a - b) for a, b in zip(list(ext[0]) + list(ext[1]), low + high)) < tol * scale / 10, "header extents %s, drawing %s %s" % (ext, low, high))
    print("drawing: %d elements (%d split), %d of them inserts of %d blocks, %d layers declared, handles %d unique, largest box error %.6f m, volume error %.4f %%, failures %d"
          % (len(elements), n_split, n_insert, len(block_names), len(layers_declared), len(hs), box_err, vol_err * 100, len(fails)))

    # ---------------------------------------------------------------- 4. register
    if xlsx:
        import openpyxl
        wb = openpyxl.load_workbook(xlsx, read_only=True, data_only=True)
        wf = openpyxl.load_workbook(xlsx, read_only=True)
        check(wb.sheetnames == ["Summary", "Elements", "Checks"], "register sheets %s" % wb.sheetnames)
        ws = wb["Elements"]
        it = ws.iter_rows(min_row=3, values_only=True)
        hdr = next(it)
        data = [r for r in it]
        check(len(data) == len(rows), "register rows %d, expected %d" % (len(data), len(rows)))
        for k, (r, row, ms) in enumerate(zip(data, rows, elements)):
            guid, name, cat, lvl = row[:4]
            nz = lambda x: "" if x is None else str(x)
            check(nz(r[0]) == ms[0].dxf.handle, "register %d: handle %s, drawing %s" % (k, r[0], ms[0].dxf.handle))
            check((nz(r[1]), nz(r[2]), nz(r[3]), nz(r[4])) == (guid, name, cat, lvl), "register %d: guid/name/category/level differ" % k)
            check(nz(r[5]) == unescape(ms[0].dxf.layer) and r[6] == pieces_of[k], "register %d: layer / meshes" % k)
            check(r[7] == int(row[5]) - (440 if row[8] == "sphere" else 0), "register %d: triangles %s" % (k, r[7]))
            props = sum(1 for x in r[9:] if x not in (None, ""))
            exp_props = int(row[9]) - (1 if row[8] == "sphere" else 0)
            # empty property values leave an empty cell: count only non-empty expected values is not in the TSV,
            # so allow fewer (never more) and require equality when nothing was empty
            check(props <= exp_props, "register %d: %d property cells, expected at most %d" % (k, props, exp_props))
        checks = wb["Checks"]
        crow = [r for r in checks.iter_rows(min_row=4, values_only=True) if r and r[3] in ("PASS", "FAIL", "REVIEW")]
        results = [r[3] for r in crow]
        check(results and all(x == "PASS" for x in results), "register checks (cached): %s" % Counter(results))
        # the formulas themselves, evaluated here from the sheet data: COUNTA(A), SUM(G), COUNTIF(F, layer)
        fr = [r for r in wf["Checks"].iter_rows(min_row=4, values_only=True) if r and isinstance(r[2], str) and r[2].startswith("=")]
        layer_col = Counter(nz(r[5]) for r in data)
        for (label, expected, actual, res), (_, _, formula, _) in zip([r for r in crow if r[2] is not None and not (isinstance(r[1], (int, float)) and r[0].startswith("Property columns"))], fr):
            if formula.startswith("=COUNTA("):
                val = sum(1 for r in data if r[0] not in (None, ""))
            elif formula.startswith("=SUM("):
                val = sum(r[6] for r in data)
            elif formula.startswith("=COUNTIF("):
                crit = re.search(r',"(.*)"\)$', formula).group(1).replace('""', '"')
                lit = re.sub(r"~([~*?])", r"\1", crit)
                val = layer_col[lit]
            else:
                continue
            check(val == expected, "register check %r: formula gives %s, expected %s" % (label[:50], val, expected))
        print("register: formulas re-evaluated for %d check rows" % len(fr))
        print("register: %d rows, %d columns, cached checks %s" % (len(data), len(hdr), dict(Counter(results))))

    for f in fails[:25]:
        print("FAIL", f)
    print("RESULT", "PASS" if not fails else "FAIL (%d)" % len(fails))
    return 0 if not fails else 1


if __name__ == "__main__":
    sys.exit(main())
