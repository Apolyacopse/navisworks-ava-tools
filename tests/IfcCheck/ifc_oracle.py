# Usage: python ifc_oracle.py <file.ifc|.ifczip> <category fixture.tsv[.gz]> <validate 0|1> <geometry 0|1> [geometry tolerance m] [expected.tsv]
# Needs: pip install ifcopenshell. Compares an IFC written by FixtureRunner --ifc with the fixture and <file.ifc>.expected.tsv
# using IfcOpenShell only (schema validation, GlobalIds, classes, storeys, every property value, world boxes).
# Independent check of an IFC written by the plugin's IfcWriter: IfcOpenShell only + the fixture + <ifc>.expected.tsv.
import sys, gzip, math, collections, time
import ifcopenshell, ifcopenshell.guid, ifcopenshell.validate, ifcopenshell.geom, ifcopenshell.util.element as ue
ifc_path, fixture, do_validate, do_geom = sys.argv[1], sys.argv[2], sys.argv[3] == '1', sys.argv[4] == '1'
geo_tol = float(sys.argv[5]) if len(sys.argv) > 5 else 1e-4   # 1 mm grid: 0.0005
exp_path = sys.argv[6] if len(sys.argv) > 6 else ifc_path + '.expected.tsv'
t0 = time.time(); fails = []
def check(name, ok, detail=''):
    print(('  PASS ' if ok else '  FAIL ') + name + (' - ' + detail if detail else '')); 
    if not ok: fails.append(name)
f = ifcopenshell.open(ifc_path); print('opened %s (%s) in %.1f s' % (ifc_path, f.schema, time.time()-t0))
if do_validate:
    log = ifcopenshell.validate.json_logger(); ifcopenshell.validate.validate(f, log, express_rules=len(f.by_type('IfcElement')) < 20000)   # rules: minutes on the 52k model
    msgs = log.statements
    check('schema validation (%s%s)' % (f.schema, ', incl. WHERE rules' if len(f.by_type('IfcElement')) < 20000 else ''), len(msgs) == 0, '%d issue(s)%s' % (len(msgs), (': ' + str(msgs[:3])) if msgs else ''))
exp = [l.rstrip('\n').split('\t') for l in open(exp_path, encoding='utf-8')]
origin = [float(x) for x in exp[0][1:]]; exp = exp[1:]
els = [e for e in f.by_type('IfcElement')]
check('element count', len(els) == len(exp), '%d in IFC, %d expected' % (len(els), len(exp)))
# order: elements written in fixture order -> sort by entity id
els.sort(key=lambda e: e.id())
gids = [e.GlobalId for e in els]
check('GlobalIds unique (all rooted entities)', len({r.GlobalId for r in f.by_type('IfcRoot')}) == len(f.by_type('IfcRoot')))
bad_gid = sum(1 for e, x in zip(els, exp) if x[0] and e.GlobalId != ifcopenshell.guid.compress(x[0].replace('-', '')))
check('GlobalId = IfcOpenShell compress(Navisworks GUID)', bad_gid == 0, '%d mismatch(es)' % bad_gid)
bad_tag = sum(1 for e, x in zip(els, exp) if (e.Tag or '') != x[0])
check('Tag = Navisworks GUID', bad_tag == 0, '%d mismatch(es)' % bad_tag)
clean = lambda t: (t or '').replace('\t', ' ').replace('\n', ' ').replace('\r', ' ')
bad = sum(1 for e, x in zip(els, exp) if e.is_a() != x[3] or clean(e.Name) != x[1][:255] or clean(e.ObjectType) != x[2][:255])
check('Name / ObjectType within IfcLabel length (255)', all(len(e.Name or '') <= 255 and len(e.ObjectType or '') <= 255 for e in els))
check('class, Name, ObjectType (category)', bad == 0, '%d mismatch(es)' % bad)
cont = {}
for rel in f.by_type('IfcRelContainedInSpatialStructure'):
    for el in rel.RelatedElements: cont[el.id()] = rel.RelatingStructure
bad = sum(1 for e, x in zip(els, exp) if e.id() not in cont or cont[e.id()].Name != x[4] or not cont[e.id()].is_a('IfcBuildingStorey'))
check('every element in exactly the expected storey', bad == 0, '%d mismatch(es)' % bad)
st = f.by_type('IfcBuildingStorey'); b = f.by_type('IfcBuilding')[0]
agg = [r for r in f.by_type('IfcRelAggregates') if r.RelatingObject == b]
check('storeys aggregated under the building', len(agg) == 1 and set(o.id() for o in agg[0].RelatedObjects) == set(s.id() for s in st), '%d storeys' % len(st))
# properties: every (tab, name, value) of the fixture element, in order
fx = []; cur = None
op = gzip.open if fixture.endswith('.gz') else open
for line in op(fixture, 'rt', encoding='utf-8'):
    p = line.rstrip('\n').split('\t'); p = [v.replace('\\n', '\n').replace('\\t', '\t').replace('\\\\', '\\') for v in p]
    if p[0] == 'E': cur = []; fx.append(cur)
    elif p[0] == 'S': cur.append((p[1], []))
    elif p[0] == 'P': cur[-1][1].append((p[1], p[2]))
fx = fx[:len(els)]
def same_name(got, want): return got == want or (got.startswith(want + ' (') and got.endswith(')'))
shared = collections.Counter()
bad_p = 0; nprops = 0; first = None
for e, src in zip(els, fx):
    got = []
    for rel in e.IsDefinedBy:
        ps = rel.RelatingPropertyDefinition
        if ps.is_a('IfcElementQuantity') or ps.Name == 'AVA Export - Storey': continue           # checked separately
        got.append((ps.Name, [(p.Name, p.NominalValue.wrappedValue if p.NominalValue else '') for p in ps.HasProperties]))
    # identical sets are shared between elements, so the order of the sets on one element is free; inside a set it is not
    base = lambda n: n[:-4] if n.endswith(' (2)') or n.endswith(' (3)') else n
    want = sorted([(t, v) for t, v in src if v], key=lambda x: (x[0], str(x[1])))
    got.sort(key=lambda g: (base(g[0]) if any(w[0] == base(g[0]) for w in want) else g[0], str([(n, v) for n, v in g[1]])))
    ok = len(got) == len(want) and all(same_name(g[0], w[0]) and len(g[1]) == len(w[1]) and
             all(gp[1] == wp[1] and same_name(gp[0], wp[0]) for gp, wp in zip(g[1], w[1])) for g, w in zip(got, want))
    names = [g[0] for g in got]
    ok = ok and len(set(names)) == len(names)          # set names unique per element
    nprops += sum(len(v) for _, v in got)
    if not ok:
        bad_p += 1
        if first is None: first = (e.GlobalId, got[:2], want[:2])
check('every property set and value equals the fixture, in order (%d properties read back)' % nprops, bad_p == 0, '%d element(s) differ%s' % (bad_p, (' e.g. ' + str(first)[:400]) if first else ''))
if len(exp[0]) > 8:
    src = {}
    for rel in f.by_type('IfcRelDefinesByProperties'):
        ps = rel.RelatingPropertyDefinition
        if ps.Name == 'AVA Export - Storey':
            for o in rel.RelatedObjects: src[o.id()] = ps.HasProperties[0].NominalValue.wrappedValue
    bad = sum(1 for e, x in zip(els, exp) if src.get(e.id()) != x[8])
    check('storey source of every element (Level property / derived / below lowest)', bad == 0, '%d mismatch(es); %s' % (bad, dict(collections.Counter(src.values()))))
    names = [s.Name for s in st]
    check('one storey per level name', len(names) == len(set(names)), str(names))
    want_h = {'FGL': 469.85, 'GF': 470.0, '1F': 480.4, 'RF': 492.45}
    if len(sys.argv) > 7 and sys.argv[7] == 'levels':
        z0 = origin[2]
        got_h = {s.Name: s.Elevation + z0 for s in st if s.Elevation is not None}
        bad_h = {k: (round(got_h.get(k, -1), 3), v) for k, v in want_h.items() if abs(got_h.get(k, -1e9) - v) > 0.01}
        check('storey heights = Revit level elevations + model offset (within 1 cm)', not bad_h, str(bad_h or got_h))
        st_gid = {s.Name: s.GlobalId for s in st}
        check('storey GlobalId = Revit level IfcGUID (GF, 1F)', st_gid.get('GF') == '3Zu5Bv0LOHrPC10026FoQQ' and st_gid.get('1F') == '15Z0v90RiHrPC20026FoKR', str(st_gid))
    agg_order = [o for o in agg[0].RelatedObjects]
    elev = [o.Elevation for o in agg_order if o.Elevation is not None]
    check('storeys aggregated in height order', elev == sorted(elev), str([(o.Name, o.Elevation) for o in agg_order]))
# ---- types, class from the model, systems, materials, codes, quantities: recomputed here from the fixture
def tab(src, name):
    d = {}
    for t, props in src:
        if t.lower() == name.lower():
            for n, v in props:
                if v.strip() and n.lower() not in d: d[n.lower()] = v.strip()
            break
    return d
def ref(v):
    import re
    m = re.match(r'^(?:LcRevitElement\()?[A-Za-z ]+ "(.*)", #-?\d+\)?$', v, re.S); return (m.group(1) if m else v).strip()
import re
bad = collections.Counter(); seen = collections.Counter(); exp_types = set()
num = lambda v: float(v.split(' ')[0].replace(',', '.'))
for e, x, src in zip(els, exp, fx):
    el, ty = tab(src, 'Element'), tab(src, 'Revit Type')
    fam = el.get('family') or ty.get('family') or ty.get('family name') or ''; typ = el.get('type') or ty.get('name') or ty.get('type name') or ''
    name = fam + ':' + typ if fam and typ else fam + typ
    t = ue.get_type(e)
    if (t.Name if t else '') != name[:255]: bad['type name'] += 1
    if t and (t.is_a() != e.is_a() + 'Type' or t.PredefinedType != e.PredefinedType or (t.ElementType or '') != typ[:255]): bad['type class / predefined type'] += 1
    exp_types.add((e.is_a(), e.PredefinedType, x[2], fam, typ) if name else None)
    own = el.get('export to ifc as', '') or ty.get('export type to ifc as', '')
    if own.startswith('Ifc'):
        seen['class from the model'] += 1
        if e.is_a() != re.sub('Type$', '', own.split('.')[0]): bad['class from the model'] += 1
        pre = [v for v in (el.get('ifc predefined type'), ty.get('type ifc predefined type')) if v and v != 'NOTDEFINED']
        if pre and e.PredefinedType != pre[0]: bad['predefined type from the model'] += 1
    if len(x) > 9 and e.PredefinedType != x[9]: bad['predefined type'] += 1
    mat = next((ref(el[p]) for p in ('material', 'structural material', 'ifcmaterial') if p in el and ref(el[p]) not in ('', 'Undefined', '<Unnamed>', '<By Category>')), None)
    m = ue.get_material(e)
    if (m.Name if m else None) != (mat[:255] if mat else None): bad['material'] += 1
    seen['material'] += mat is not None
    want_s = sorted({q.strip() for q in el.get('system name', '').split(',') if q.strip()}) or ([el['service type']] if 'service type' in el else [])
    got_s = sorted(r.RelatingGroup.Name for r in e.HasAssignments if r.is_a('IfcRelAssignsToGroup'))
    if got_s != want_s: bad['system'] += 1
    seen['system'] += bool(want_s)
    want_c = sorted(c for c in (ty.get('omniclass number') or el.get('omniclass number'), ty.get('assembly code') or el.get('assembly code')) if c)
    got_c = sorted(r.RelatingClassification.Identification for r in e.HasAssociations if r.is_a('IfcRelAssociatesClassification'))
    if got_c != want_c: bad['classification code'] += 1
    seen['classification code'] += bool(want_c)
    qs = [r.RelatingPropertyDefinition for r in e.IsDefinedBy if r.RelatingPropertyDefinition.is_a('IfcElementQuantity')]
    if e.is_a() in ('IfcCableCarrierSegment', 'IfcCableSegment') and re.match(r'^[\d.,]+ m$', el.get('length', '')):
        seen['length quantity'] += 1
        if len(qs) != 1 or abs(qs[0].Quantities[0].LengthValue - num(el['length'])) > 1e-9 or not qs[0].Quantities[0].Description.endswith(el['length']): bad['length quantity'] += 1
check('type, class and predefined type from the model, material, system, code, length: recomputed from the fixture', not bad, str(dict(bad) or dict(seen)))
check('one type object per class, category, family and type', len(f.by_type('IfcTypeProduct')) == len(exp_types - {None}), '%d types' % len(f.by_type('IfcTypeProduct')))
check('elements placed relative to their storey', all(e.ObjectPlacement.PlacementRelTo == cont[e.id()].ObjectPlacement for e in els if e.id() in cont))
check('every type map used only by its own elements', all(ue.get_type(p) == t for t in f.by_type('IfcTypeProduct') for m in (t.RepresentationMaps or []) for i in m.MapUsage
      for r in f.get_inverse(i) if r.is_a('IfcShapeRepresentation') for d in r.OfProductRepresentation for p in d.ShapeOfProduct))
fs = f.by_type('IfcTriangulatedFaceSet')
check('closed flag set (every fixture mesh is a solid)', all(s.Closed is True for s in fs), '%d stored shapes for %d elements' % (len(fs), len(els)))
site = f.by_type('IfcSite')[0]
loc = site.ObjectPlacement.RelativePlacement.Location.Coordinates
mc = f.by_type('IfcMapConversion')
if mc:
    check('georeferenced: map conversion carries the origin, site at zero', (mc[0].Eastings, mc[0].Northings, mc[0].OrthogonalHeight) == tuple(origin) and loc == (0., 0., 0.) and
          mc[0].TargetCRS.Name.startswith('EPSG:') and mc[0].SourceCRS.is_a() == 'IfcGeometricRepresentationContext', mc[0].TargetCRS.Name + str(tuple(origin)))
else: check('site placed at the local origin', all(abs(a - b) < 1e-6 for a, b in zip(loc, origin)), str(loc))
if do_geom:
    s = ifcopenshell.geom.settings(); s.set('use-world-coords', True); shift = origin if mc else [0, 0, 0]
    it = ifcopenshell.geom.iterator(s, f, 4); boxes = {}
    if it.initialize():
        while True:
            sh = it.get(); v = sh.geometry.verts
            xs, ys, zs = v[0::3], v[1::3], v[2::3]
            boxes[sh.id] = (min(xs), min(ys), min(zs), max(xs), max(ys), max(zs))
            if not it.next(): break
    worst = 0.0; bad_g = 0
    for e, x in zip(els, exp):
        want = [float(v) - shift[k % 3] for k, v in enumerate(x[5].split(','))]
        got = boxes.get(e.id())
        if got is None: bad_g += 1; continue
        d = max(abs(a - b) for a, b in zip(got, want)); worst = max(worst, d)
        if d > geo_tol * (1.42 if e.ObjectPlacement.RelativePlacement.RefDirection else 1) + 1e-6: bad_g += 1    # turned: half a grid step on two axes
    check('geometry: world box of every element (IfcOpenShell kernel) within %.1f mm of the source' % (geo_tol * 1000), bad_g == 0, '%d bad, worst %.6f m, %d shapes' % (bad_g, worst, len(boxes)))
print('%s in %.1f s' % ('ALL CHECKS PASSED' if not fails else '%d FAILED: %s' % (len(fails), fails), time.time() - t0))
