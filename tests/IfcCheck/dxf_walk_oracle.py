# Usage: python dxf_walk_oracle.py <walk.dxf> [turned] - checks a DXF from WalkBench --ifc-walk walk.dxf against <walk.dxf>.expected.tsv
# (GUID -> world box of the element's own fake geometry, child elements excluded). Reads with ezdxf only.
import sys
import ezdxf
from collections import defaultdict
path = sys.argv[1]
doc = ezdxf.readfile(path)
audit = doc.audit()
fails = []
exp = {}
for line in open(path + '.expected.tsv'):
    g, b = line.rstrip('\n').split('\t')
    exp[g] = [float(v) for v in b.split(',')]
boxes = defaultdict(lambda: [1e300, 1e300, 1e300, -1e300, -1e300, -1e300])
count = defaultdict(int)
def points(e):
    if e.dxftype() == 'MESH': return [tuple(v) for v in e.vertices]
    if e.dxftype() == 'POLYLINE': return [tuple(v.dxf.location) for v in e.vertices if v.dxf.flags == 192]
    raise SystemExit('unexpected entity ' + e.dxftype())
blocks = {b.name: [p for e in b for p in points(e)] for b in doc.blocks if not b.name.startswith('*')}
for e in doc.modelspace():
    xd = dict(t[1].split(': ', 1) for t in e.get_xdata('AVA_TOOLS') if t[0] == 1000)
    g = xd.get('GUID', '')
    if not g:
        continue
    count[g] += xd.get('Part', '1 of').startswith('1 of')
    b = boxes[g]
    for p in (e.matrix44().transform_vertices(blocks[e.dxf.name]) if e.dxftype() == 'INSERT' else points(e)):
        for d in range(3):
            b[d] = min(b[d], p[d] / 1000.0); b[d + 3] = max(b[d + 3], p[d] / 1000.0)
worst = 0
bad = 0
for g, b in exp.items():
    if g not in boxes:
        bad += 1
        continue
    d = max(abs(x - y) for x, y in zip(boxes[g], b))
    worst = max(worst, d)
    bad += d > (0.0009 if len(sys.argv) > 2 else 0.0005) + 0.00002
dups = [g for g, n in count.items() if n != 1]
print('audit errors %d; elements with GUID %d, expected %d; written more than once %d; boxes off by more than the grid allows %d; worst %.6f m'
      % (len(audit.errors), len(boxes), len(exp), len(dups), bad, worst))
ok = not audit.errors and set(boxes) == set(exp) and not dups and bad == 0
print('ALL CHECKS PASSED' if ok else 'FAILED')
sys.exit(0 if ok else 1)
