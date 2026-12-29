# Usage: python sources_oracle.py <folder of WalkBench --sources>  - reads sources.ifc (IfcOpenShell) and sources.dxf (ezdxf)
# and compares them with the elements written out by hand here (tests/WalkBench/SourceTest.cs builds the models).
import sys, collections
import ifcopenshell, ifcopenshell.validate, ifcopenshell.geom, ifcopenshell.util.element as ue, ezdxf
d = sys.argv[1]; fails = 0
def check(ok, what):
    global fails; fails += not ok; print(('  PASS ' if ok else '  FAIL ') + what)
# name -> (category = DXF layer, IFC class, storey or None = from the height)
want = [('Wall:200mm:345678', 'IfcWallStandardCase', 'IfcWall', 'Level 1'), ('Door 1', 'IfcDoor', 'IfcDoor', 'Level 1'), ('Flight 1', 'IfcStairFlight', 'IfcStairFlight', 'Level 2'),
        ('Flight 2', 'IfcStairFlight', 'IfcStairFlight', 'Level 2'), ('Pipe 1', 'IfcPipeSegment', 'IfcPipeSegment', 'GF'), ('Pipe 2', 'IfcPipeSegment', 'IfcPipeSegment', 'GF'),
        ('Pump 1', 'Composite', 'IfcBuildingElementProxy', None), ('Pump 2', 'Composite', 'IfcBuildingElementProxy', None), ('Pump 3', 'Composite', 'IfcBuildingElementProxy', None),
        ('Valve 1', '0', 'IfcBuildingElementProxy', None), ('Valve 2', '0', 'IfcBuildingElementProxy', None), ('Valve 3', '0', 'IfcBuildingElementProxy', None),
        ('3D Solid', 'E-CABLE-TRAY', 'IfcBuildingElementProxy', None), ('Lamp A', 'E-LIGHT', 'IfcBuildingElementProxy', None), ('Cable', 'E-LIGHT', 'IfcBuildingElementProxy', None),
        ('Pump', 'E-LIGHT', 'IfcBuildingElementProxy', None), ('Motor', 'E-LIGHT', 'IfcBuildingElementProxy', None), ('Pipe', 'Pipes', 'IfcPipeSegment', 'L1'), ('Beam', 'IfcBeam', 'IfcBeam', 'L2')]
f = ifcopenshell.open(d + '/sources.ifc')
log = ifcopenshell.validate.json_logger(); ifcopenshell.validate.validate(f, log, express_rules=True)
check(not log.statements, 'IFC: schema and rules, %d issue(s) %s' % (len(log.statements), str(log.statements[:2])[:400]))
els = {e.Name: e for e in f.by_type('IfcElement')}
check(sorted(e.Name for e in f.by_type('IfcElement')) == sorted(w[0] for w in want), 'IFC: exactly the expected elements (%d)' % len(els))
bad = [(w, els[w[0]].is_a(), els[w[0]].ObjectType, ue.get_container(els[w[0]]).Name) for w in want if w[0] in els and
       (els[w[0]].is_a() != w[2] or els[w[0]].ObjectType != w[1] or (w[3] and ue.get_container(els[w[0]]).Name != w[3]))]
check(not bad, 'IFC: class, category and storey of every element %s' % bad[:3])
paths = [ue.get_pset(e, 'AVA Source', 'Path') for n, e in els.items() if n != 'Pipe']
check(all(paths) and ue.get_pset(els['Pipe'], 'AVA Source') is None, "IFC: 'AVA Source' with the tree path on every element that is not from Revit, none on the Revit pipe")
reps = els['Cable'].Representation.Representations
pts = [[p.Coordinates for p in c.Points] for c in reps[0].Items]
check(reps[0].RepresentationIdentifier == 'Axis' and [len(p) for p in pts] == [4, 2], 'IFC: the cable is one path of 4 points and one loose segment: %s' % pts)
s = ifcopenshell.geom.settings(); n = 0
for e in els.values():
    if e.Name != 'Cable': n += len(ifcopenshell.geom.create_shape(s, e).geometry.faces) > 0
check(n == len(want) - 1, 'IFC: the geometry kernel builds every other element (%d)' % n)
doc = ezdxf.readfile(d + '/sources.dxf'); au = doc.audit()
check(not au.errors and not au.fixes, 'DXF: audit errors %d, fixes %d' % (len(au.errors), len(au.fixes)))
got = collections.OrderedDict()
for e in doc.modelspace():
    xd = dict(t.value.split(': ', 1) for t in e.get_xdata('AVA_TOOLS') if t.code == 1000)
    got.setdefault(xd['Name'], []).append((e, xd))
check(sorted(got) == sorted(w[0] for w in want), 'DXF: exactly the expected elements')
check(all(x[0].dxf.layer == w[1] and x[1]['Category'] == w[1] for w in want for x in got[w[0]]), 'DXF: layer = category of every element')
c = got['Cable']
check([x[0].dxftype() for x in c] == ['POLYLINE', 'LINE'] and [x[1]['Part'] for x in c] == ['1 of 2', '2 of 2'] and c[0][0].is_3d_polyline and len(c[0][0].vertices) == 4, 'DXF: the cable is a 3D polyline and a line')
p = [tuple(round(v, 4) for v in x.dxf.location) for x in c[0][0].vertices]; o = p[0]
rel = [tuple(round(a - b, 3) for a, b in zip(q, o)) for q in p]
check(rel == [(0, 0, 0), (500, 0, 0), (500, 400, 0), (500, 400, 300)], 'DXF: the cable has the source lengths (mm): %s' % rel)
print('ALL CHECKS PASSED' if not fails else 'FAILED: %d' % fails); sys.exit(fails > 0)
