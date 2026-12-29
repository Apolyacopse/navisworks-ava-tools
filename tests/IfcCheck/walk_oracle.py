# Usage: python walk_oracle.py <walk.ifc> <validate 0|1> [turned] - checks an IFC from WalkBench --ifc-walk against <walk.ifc>.expected.tsv (IfcOpenShell only).
import sys, ifcopenshell, ifcopenshell.validate, ifcopenshell.geom, ifcopenshell.guid
path, validate = sys.argv[1], sys.argv[2] == '1'
f = ifcopenshell.open(path); fails = []
def check(n, ok, d=''):
    print(('  PASS ' if ok else '  FAIL ') + n + (' - ' + d if d else ''))
    if not ok: fails.append(n)
if validate:
    log = ifcopenshell.validate.json_logger(); ifcopenshell.validate.validate(f, log)
    check('schema validation', not log.statements, '%d issue(s) %s' % (len(log.statements), str(log.statements[:2])[:300]))
exp = {}
for line in open(path + '.expected.tsv'):
    g, b = line.rstrip('\n').split('\t'); exp[g] = [float(v) for v in b.split(',')]
els = f.by_type('IfcElement'); tagged = [e for e in els if e.Tag]
check('every GUID element present once', sorted(e.Tag for e in tagged) == sorted(exp), '%d tagged, %d expected' % (len(tagged), len(exp)))
check('GlobalId = compress(GUID)', all(e.GlobalId == ifcopenshell.guid.compress(e.Tag.replace('-', '')) for e in tagged))
s = ifcopenshell.geom.settings(); s.set('use-world-coords', True)
it = ifcopenshell.geom.iterator(s, f, 4); boxes = {}
if it.initialize():
    while True:
        sh = it.get(); v = sh.geometry.verts
        boxes[sh.id] = (min(v[0::3]), min(v[1::3]), min(v[2::3]), max(v[0::3]), max(v[1::3]), max(v[2::3]))
        if not it.next(): break
worst = 0; bad = 0
for e in tagged:
    d = max(abs(a - b) for a, b in zip(boxes[e.id()], exp[e.Tag])); worst = max(worst, d); bad += d > (2e-4 if len(sys.argv) > 3 else 1e-4) + 1e-9     # third argument: turned elements (the 0.1 mm grid stands at an angle)
check('world box of every GUID element (IfcOpenShell kernel) = its own fake geometry', bad == 0, '%d bad, worst %.6f m' % (bad, worst))
print('ALL CHECKS PASSED' if not fails else 'FAILED: %s' % fails)
