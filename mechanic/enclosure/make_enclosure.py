"""Gehäuse ESP32 Logic Analyzer (zweiteilig) für SolidCraft.

python -I make_enclosure.py   schreibt logic-analyzer.json und die Testskripte.
Danach: solidcraft-cli run logic-analyzer.json --out logic-analyzer.step --save logic-analyzer.sc
Zuletzt print_files.py: dreht die STL-Dateien in die Drucklage.
Nullpunkt = Pin 1 der linken Pinreihe (J1), X nach rechts, Y zur Antenne, Z ab Gehäuseunterseite.
Werte mit NACHMESSEN stammen aus Fotos. Nach dem Messen hier ändern und neu erzeugen.
"""
import json
PAR = [  # Name, Wert, Bedeutung
 ("usbFront", "56.5", "Pin 1 bis Vorderkante USB-Buchsen (NACHMESSEN)"),
 ("usbA", "6.55", "USB-Buchse Power: Mitte ab linker Pinreihe (NACHMESSEN)"),
 ("usbB", "18.55", "USB-Buchse COM: Mitte ab linker Pinreihe (NACHMESSEN)"),
 ("usbZ", "1.6", "USB-Mitte über Oberseite ESP32-Board (NACHMESSEN)"),
 ("stripH", "2.5", "Kunststoff der Stiftleisten (NACHMESSEN)"),
 ("espT", "1.6", "Dicke ESP32-Board (NACHMESSEN)"),
 ("jH", "9.1", "Höhe Wannenstecker über Trägerplatine"),
 ("bL", "-3.5", "Trägerplatine links"), ("bR", "39.4", "Trägerplatine rechts"),
 ("bT", "8.4", "Trägerplatine Antennenseite"), ("bB", "-55", "Trägerplatine USB-Seite"), ("pcbT", "1.6", "Trägerplatine Dicke"),
 ("jY", "-27.94", "Wannenstecker Mitte"), ("jW", "28.4", "Öffnung Wannenstecker (Stecker 28,08)"),
 ("jOut", "2", "Überstand Wannenstecker, bündig mit außen"),
 ("wall", "1.6", "Wandstärke"), ("wallU", "1.2", "Wandstärke USB-Seite"), ("bottom", "1.4", "Boden"), ("lidT", "1.5", "Deckel"),
 ("tail", "1.8", "Luft unter der Platine für gekürzte Pins"),
 ("colD", "7.2", "Säule am Oberteil"), ("insD", "4", "Bohrung Gewindeeinsatz M3 (d3 = 4,0)"), ("insH", "7.1", "Bohrtiefe (Einsatz 5,7)"),
 ("seat", "1.8", "Versenkung Schraubenkopf (1,65 hoch)"), ("headD", "6.4", "Bohrung Schraubenkopf (5,7)"), ("holeD", "3.4", "Durchgang M3"),
 ("clear", "0.15", "Spiel Säule zur Wand"), ("rim", "0.1", "Fuge, damit die Säulen die Platine klemmen"),
 ("rOut", "4", "Außenradius"), ("rIn", "3", "Innenradius"), ("edge", "0.8", "Fase Deckelkante"), ("engr", "0.4", "Gravurtiefe"),
 ("s1x", "-0.3", "Schraube 1 (Antennenecke) X"), ("s1y", "5.5", "Schraube 1 Y"),
 ("s2x", "bR - 4.5", "Schraube 2 (USB-Ecke) X"), ("s2y", "bB + 5", "Schraube 2 Y"),
 ("p1x", "bR - 4.5", "Stützzapfen 1 X"), ("p1y", "-3", "Stützzapfen 1 Y"), ("p2x", "7.5", "Stützzapfen 2 X"), ("p2y", "bB + 5", "Stützzapfen 2 Y"),
 ("X0", "cx0 - wall", "außen links"), ("X1", "bR + jOut", "außen rechts = Vorderkante Wannenstecker"),
 ("Y0", "-usbFront", "außen USB-Seite = Vorderkante USB-Buchsen"), ("Y1", "cy1 + wall", "außen Antennenseite"),
 ("cx0", "s1x - colD/2 - clear", "innen links"), ("cx1", "X1 - wall", "innen rechts"), ("cy0", "Y0 + wallU", "innen USB-Seite"), ("cy1", "s1y + colD/2 + clear", "innen Antennenseite"),
 ("pb", "bottom + tail", "Platine unten"), ("pt", "pb + pcbT", "Platine oben"), ("split", "pt + stripH + espT + usbZ", "Trennebene = Mitte USB"),
 ("lidIn", "pt + jH + 0.3", "Deckel innen"), ("H", "lidIn + lidT", "Gesamthöhe"), ("xm", "(X0 + X1)/2", "Mitte X")]
# Reihenfolge nach Abhängigkeit ordnen
import re
names = {n for n, _, _ in PAR}; order, done = [], set(); todo = list(PAR)
while todo:
    for p in todo:
        if set(re.findall(r"[A-Za-z]\w*", p[1])) & names <= done: order.append(p); done.add(p[0]); todo.remove(p); break
    else: raise SystemExit("Kreisbezug")
def values(change={}):
    v = {}
    for n, e, _ in order: v[n] = eval(str(change.get(n, e)), {}, v)
    return v

def build(change={}):
    V = values(change); C = []
    def cmd(c, **p): C.append({"command": c, "params": p})
    for n, e, t in order:
        e = str(change.get(n, e)); cmd("parameters.add", name=n, expression=re.sub(r"(?<![\w.])(\d+(?:\.\d+)?)(?![\w.])", r"\1 mm", e) if not re.search(r"/2", e) else re.sub(r"(?<![\w./])(\d+\.\d+)", r"\1 mm", e), comment=t)
    M = {"command": "inspect.measure", "params": {"summary": True}}
    def rr(x0, y0, x1, y1, r): cmd("sketch.rectangle.rounded", p0=[x0, y0], p1=[x1, y1], radius=r)
    def ext(name, z, rects, d, op, body=None, target=None, plane="XY"):
        cmd("sketch.create", plane=plane, offset=z, name=name + "_Skizze")
        for r in rects: rr(*r)
        cmd("sketch.finish"); p = dict(distance=d, operation=op, name=name)
        if body: p["body_name"] = body
        if target: p["targets"] = [target]
        cmd("solid.extrude", **p)
    def cyl(name, x, y, z, d, h, op, t): cmd("solid.cylinder", diameter=d, height=h, base=[x, y, z], operation=op, targets=[t], name=name)
    def box(name, x0, y0, z0, x1, y1, z1, op, t=None):
        p = dict(length=f"({x1}) - ({x0})", width=f"({y1}) - ({y0})", height=f"({z1}) - ({z0})", center=[f"(({x0}) + ({x1}))/2", f"(({y0}) + ({y1}))/2", f"(({z0}) + ({z1}))/2"], operation=op, name=name)
        if t: p["targets"] = [t]
        else: p["body_name"] = name
        cmd("solid.box", **p)
    U, O = "Unterteil", "Oberteil"; outer = ("X0", "Y0", "X1", "Y1", "rOut"); inner = ("cx0", "cy0", "cx1", "cy1", "rIn")
    def ring(name, z, i, h): ext(name, z, [("X0 - 5 mm", "Y0 - 5 mm", "X1 + 5 mm", "Y1 + 5 mm", "rOut + 5 mm"), (f"X0 + {i}", f"Y0 + {i}", f"X1 - {i}", f"Y1 - {i}", f"rOut - {i}")], h, "cut", target=U)
    SCREWS = (("1", "s1x", "s1y"), ("2", "s2x", "s2y")); PEGS = (("1", "p1x", "p1y"), ("2", "p2x", "p2y"))
    # --- Unterteil (schwarz) ---
    ext("Block_U", "0 mm", [outer], "split", "new", body=U); C.append(M)
    ext("Innenraum_U", "bottom", [inner], "H", "cut", target=U); C.append(M)
    ring("Schattenfuge", "0 mm", "0.8 mm", "0.8 mm"); ring("Rille1", "2.2 mm", "0.4 mm", "0.8 mm"); ring("Rille2", "3.6 mm", "0.4 mm", "0.8 mm"); ring("Trennfuge", "split - 0.6 mm", "0.4 mm", "0.7 mm")
    C.append(M)
    for n, x, y in PEGS: cyl("Stuetze" + n, x, y, "bottom", "7 mm", "tail", "join", U); cyl("Zapfen" + n, x, y, "pb - 0.5 mm", "2.9 mm", "pcbT + 0.5 mm", "join", U)
    for n, x, y in SCREWS: cyl("Dom" + n, x, y, "bottom", "8 mm", "tail", "join", U)
    for n, x, y in SCREWS: cyl("Durchgang" + n, x, y, "-1 mm", "holeD", "pb + 2 mm", "cut", U); cyl("Senkung" + n, x, y, "-1 mm", "headD", "seat + 1 mm", "cut", U)
    C.append(M)
    jr = lambda z0, z1: ("jY - jW/2", z0, "jY + jW/2", z1, "0.3 mm")
    ext("Stecker_U", "cx1 - 0.5 mm", [jr("pt - 0.2 mm", "H + 5 mm")], "wall + 1.5 mm", "cut", target=U, plane="YZ")
    usb = [(f"{u} - 4.7 mm", "-(split + 1.85 mm)", f"{u} + 4.7 mm", "-(split - 1.85 mm)", "1.84 mm") for u in ("usbA", "usbB")]
    ext("USB_U", "Y0 - 1 mm", usb, "wallU + 1.5 mm", "cut", target=U, plane="XZ"); C.append(M)
    # --- Oberteil (grau) ---
    ext("Block_O", "split + rim", [outer], "H - split - rim", "new", body=O)
    cmd("solid.chamfer", edges=[[round(V["xm"], 3), round(V["Y1"], 3), round(V["H"], 3)]], distance="edge", name="Fase"); C.append(M)
    ext("Innenraum_O", "split - 1 mm", [inner], "lidIn - split + 1 mm", "cut", target=O); C.append(M)
    for n, x, y in SCREWS: cyl("Saeule" + n, x, y, "pt", "colD", "lidIn - pt + 0.5 mm", "join", O); cyl("Einsatz" + n, x, y, "pt - 1 mm", "insD", "insH + 1 mm", "cut", O)
    C.append(M)
    box("Fuehrung_L", "cx0 + 0.2 mm", "cy0 + 5 mm", "split - 2.3 mm", "cx0 + 1.4 mm", "cy0 + 13 mm", "lidIn + 0.3 mm", "join", O)
    box("Fuehrung_R", "cx1 - 1.4 mm", "-5.5 mm", "split - 2.3 mm", "cx1 - 0.2 mm", "2.5 mm", "lidIn + 0.3 mm", "join", O)
    ext("Stecker_O", "cx1 - 0.5 mm", [jr("pt - 1 mm", "lidIn")], "wall + 1.5 mm", "cut", target=O, plane="YZ")
    ext("USB_O", "Y0 - 1 mm", usb, "wallU + 1.5 mm", "cut", target=O, plane="XZ"); C.append(M)
    for i in range(9): ext(f"Luft{i+1}", "lidIn - 1 mm", [(f"xm + {(i-4)*3.2-2:.1f} mm - 0.8 mm".replace("+ -", "- "), "jY - 10.5 mm", f"xm + {(i-4)*3.2-2:.1f} mm + 0.8 mm".replace("+ -", "- "), "jY + 11.5 mm", "0.79 mm")], "lidT + 3 mm", "cut", target=O)
    C.append(M)
    # --- Schrift: 0,4 mm vertieft; dieselben Buchstaben als Einlage für Zweifarbdruck ---
    TOP = [("LOGIC ANALYZER", ["xm", "0.5 mm"], 3.6), ("ESP32-S3", ["xm", "-7.5 mm"], 3.6), ("USB", ["usbA", "Y0 + 8.6 mm"], 3), ("Power", ["usbA", "Y0 + 4 mm"], 2.4), ("COM", ["usbB", "Y0 + 8.6 mm"], 3), ("PC", ["usbB", "Y0 + 4 mm"], 2.4)]
    SIDE = [("D7", ["jY - 8.89 mm", "-2.6 mm"], 2.8), ("3.3 V MAX", ["jY", "1.3 mm"], 2.2), ("D0", ["jY + 8.89 mm", "-2.6 mm"], 2.8)]  # D7 und D0 genau über ihren Pins
    def text(name, plane, items, offset=None, **ex):
        k = dict(plane=plane, name=name + "_Skizze")
        if offset: k["offset"] = offset
        cmd("sketch.create", **k)
        for s, at, h in items: cmd("sketch.text", text=s, at=at, height=h, align="center", font="Segoe UI", bold=True)
        cmd("sketch.finish"); cmd("solid.extrude", distance="engr", direction="negative", name=name, **ex)
    side = {"origin": ["X1 - 4.9 mm", "0 mm", "H"], "x_dir": [0, 1, 0], "y_dir": [-1, 0, 0]}
    text("Schrift_oben", "XY", TOP, offset="H", operation="cut", targets=[O]); text("Schrift_Seite", side, SIDE, operation="cut", targets=[O]); C.append(M)
    text("Schrift_J3", {"origin": ["X1", "0 mm", "0 mm"], "x_dir": [0, 1, 0], "y_dir": [0, 0, 1]}, [("D7", ["jY - jW/2 - 2.8 mm", "pb + 3 mm"], 2), ("D0", ["jY + jW/2 + 2.8 mm", "pb + 3 mm"], 2)], operation="cut", targets=[U]); C.append(M)
    core = list(C)
    text("EinlageA", "XY", TOP, offset="H", operation="new", body_name="EinlageA"); text("EinlageB", side, SIDE, operation="new", body_name="EinlageB")
    nm = lambda n, k: [n] + [f"{n} ({i})" for i in range(2, k + 1)]
    full = C + [{"command": "file.export", "params": {"path": f"logic-analyzer-{f}.stl", "bodies": b}} for f, b in (("unterteil", [U]), ("oberteil", [O]), ("schrift", nm("EinlageA", 34) + nm("EinlageB", 11)))]
    # --- Einbauteile für die Passprobe ---
    C = list(core); esp = "pt + stripH"; et = "pt + stripH + espT"
    ext("Platine", "pb", [("bL", "bB", "bR", "bT", "2 mm")], "pcbT", "new", body="Platine")
    for n, x, y in SCREWS + tuple(("z" + a, b, c) for a, b, c in PEGS): cyl("Loch" + n, x, y, "pb - 1 mm", "3.2 mm", "4 mm", "cut", "Platine")
    box("ESP", "-1.5 mm", "-(usbFront - 1.4 mm)", esp, "26.9 mm", "1.6 mm", et, "new"); box("Modul", "3.7 mm", "-17.3 mm", et, "21.7 mm", "8.2 mm", et + " + 3.1 mm", "new")
    for n, x in (("L", 0), ("R", 25.4)):
        box("Leiste" + n, f"{x-1.27} mm", "-54.6 mm", "pt", f"{x+1.27} mm", "1.27 mm", esp, "new"); box("Pins" + n, f"{x-.85} mm", "-54.2 mm", "pb - 1.5 mm", f"{x+.85} mm", "0.85 mm", "pb", "new"); box("Stifte" + n, f"{x-.4} mm", "-53.8 mm", et, f"{x+.4} mm", "0.4 mm", et + " + 1.5 mm", "new")
    ext("USB", "Y0", [(f"{u} - 4.47 mm", "-(split + 1.6 mm)", f"{u} + 4.47 mm", "-(split - 1.6 mm)", "1.59 mm") for u in ("usbA", "usbB")], "7.4 mm", "new", body="USB", plane="XZ")
    box("Wannenstecker", "bR + jOut - 8.95 mm", "jY - 14.04 mm", "pt", "bR + jOut - 0.05 mm", "jY + 14.04 mm", "pt + jH", "new"); box("J3Stifte", "bR + jOut - 13.6 mm", "jY - 9.3 mm", "pb - 1.4 mm", "bR + jOut - 10.4 mm", "jY + 9.3 mm", "pb", "new")
    for n, x, y in SCREWS:
        for part, d, z, h in (("Schraube", "3 mm", "seat", "10 mm"), ("Kopf", "5.7 mm", "seat - 1.65 mm", "1.65 mm")): cmd("solid.cylinder", diameter=d, height=h, base=[x, y, z], operation="new", body_name=part + n, name=part + n)
    test = C + [M, {"command": "inspect.interference", "params": {}}]
    return full, test, V
if __name__ == "__main__":
    def save(n, c): json.dump({"commands": c}, open(n, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    full, test, V = build(); save("logic-analyzer.json", full); save("test-passung.json", test)
    print(f"Außenmaß {V['X1']-V['X0']:.2f} x {V['Y1']-V['Y0']:.2f} x {V['H']:.2f} mm, Unterteil {V['split']:.2f}, Platine {V['pb']:.2f}")
    big = {"usbFront": "58.5", "bB": "-57", "bR": "43.4", "jH": "11.1", "stripH": "3.5", "usbB": "19.5"}
    _, t2, V2 = build(big); save("test-groesse.json", t2); print(f"Größentest {V2['X1']-V2['X0']:.2f} x {V2['Y1']-V2['Y0']:.2f} x {V2['H']:.2f} mm")
