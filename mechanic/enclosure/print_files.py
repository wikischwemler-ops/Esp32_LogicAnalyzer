"""Dreht Oberteil und Schrift mit der Deckelfläche nach unten (Drucklage) und prüft die Netze."""
import struct, collections
def load(f):
    d = open(f, "rb").read(); n = struct.unpack("<I", d[80:84])[0]
    return [[struct.unpack("<3f", d[84+50*i+12+12*k:84+50*i+24+12*k]) for k in range(3)] for i in range(n)]
def save(f, T):
    with open(f, "wb") as o:
        o.write(b"\0"*80 + struct.pack("<I", len(T)))
        for t in T: o.write(struct.pack("<12fH", 0, 0, 0, *t[0], *t[1], *t[2], 0))
top = load("logic-analyzer-oberteil.stl"); H = max(p[2] for t in top for p in t)
for n, out in (("unterteil", "lower"), ("oberteil", "upper"), ("schrift", "lettering")):
    T = load(f"logic-analyzer-{n}.stl")
    if n != "unterteil": T = [[(x, -y, H - z) for x, y, z in t] for t in T]
    save(f"print-{out}.stl", T); E = collections.Counter((t[a], t[b]) for t in T for a, b in ((0, 1), (1, 2), (2, 0)))
    lo, hi = ([f(p[k] for t in T for p in t) for k in range(3)] for f in (min, max))
    print(n, "offene Kanten", sum(E.get((b, a), 0) != k for (a, b), k in E.items()), "Größe", [round(h-l, 2) for l, h in zip(lo, hi)], "z ab", round(lo[2], 3))
