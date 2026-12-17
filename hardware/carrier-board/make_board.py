"""Generates the carrier board (KiCad 10): schematic and PCB from one pin table.

Run with KiCad's own Python:  "<KiCad>\\bin\\python.exe" make_board.py
All positions in mm, relative to pin 1 of socket J1 (x to the right, y down).
"""
import os, re, sys, uuid
import pcbnew

HERE = os.path.dirname(os.path.abspath(__file__))
NAME = "carrier-board"
SHARE = os.path.join(os.path.dirname(os.path.dirname(sys.executable)), "share", "kicad")
P = 2.54

# Pin names of the ESP32-S3 board, seen from the top, antenna end first
J1 = "3V3 3V3 RST 4 5 6 7 15 16 17 18 8 3 46 9 10 11 12 13 14 5V GND".split()
J2 = "GND TX RX 1 2 42 41 40 39 38 37 36 35 0 45 48 47 21 20 19 GND GND".split()
CHANNELS = ["4", "5", "6", "7", "15", "16", "17", "18"]  # GPIO of D0..D7

def net_of(pin):
    if pin == "GND": return "GND"
    return f"D{CHANNELS.index(pin)}" if pin in CHANNELS else ""

NETS = {"J1": [net_of(p) for p in J1], "J2": [net_of(p) for p in J2],
        "J3": [n for k in range(8) for n in (f"D{k}", "GND")]}  # odd pins: signal, even pins: its own ground

# Board geometry
LEFT, RIGHT, TOP, BOTTOM = -3.5, 39.4, -8.4, 54.55   # BOTTOM = bB of the enclosure (the edge sits in a groove of the wall)
ROWS = 25.4            # distance between the pin rows of the ESP32-S3 board
OVERHANG = 2.0         # the box header sticks out this far, to end flush with the enclosure
SHIFT = 4              # the header sits this many pins further from the antenna than the signals
J3X, J3Y = RIGHT + OVERHANG - 13.28, (3 + SHIFT) * P + P / 2   # pin 1 of the box header
HOLES = [(-0.3, -5.5), (34.9, 3), (7.5, BOTTOM - 5), (34.9, BOTTOM - 5)]   # first and last: screws in opposite corners; others: support pins

WIDE, NARROW = 0.6, 0.4  # signal tracks; narrow only between two pins of J2

def route(k):
    """Corners of signal Dk and the track width from there on: away from the antenna, then between two pins of J2 to the header."""
    y0, y1 = (3 + k) * P, J3Y + k * P
    return [(0, y0, WIDE), (4, y0, WIDE), (4 + y1 - y0, y1, WIDE), (ROWS - 1.6, y1, NARROW), (ROWS + 1.4, y1, WIDE), (J3X, y1, 0)]

OX, OY = 110.0, 70.0   # position on the sheet

# The ESP32-S3 board plugs into two socket rows, each made of a 1x10 and a 1x12 socket strip (5.7 mm high)
PARTS = {"J1": ("Connector_PinSocket_2.54mm", "PinSocket_1x22_P2.54mm_Vertical", "ESP32-S3 left row"),
         "J2": ("Connector_PinSocket_2.54mm", "PinSocket_1x22_P2.54mm_Vertical", "ESP32-S3 right row"),
         "J3": ("Connector_IDC", "IDC-Header_2x08_P2.54mm_Horizontal", "D0-D7 + GND0-GND7")}
for i in range(4): PARTS[f"H{i+1}"] = ("MountingHole", "MountingHole_3.2mm_M3", "M3")

def uid(key): return str(uuid.uuid5(uuid.NAMESPACE_URL, "esp32-la-carrier/" + key))  # same file on every run

# ---------------------------------------------------------------- schematic
def schematic():
    def symbol(lib, name):
        s = open(os.path.join(SHARE, "symbols", lib + ".kicad_sym"), encoding="utf-8").read()
        i = s.index(f'(symbol "{name}"'); d = 0; quoted = False
        for j in range(i, len(s)):
            c = s[j]
            if c == '"' and s[j - 1] != "\\": quoted = not quoted
            if quoted: continue
            d += (c == "(") - (c == ")")
            if d == 0: break
        return s[i:j + 1].replace(f'(symbol "{name}"', f'(symbol "{lib}:{name}"', 1)
    def pins(sym):
        return {m[3]: (float(m[0]), float(m[1]), float(m[2])) for m in
                re.findall(r'\(pin \w+ \w+\s*\(at ([-\d.]+) ([-\d.]+) ([-\d.]+)\).*?\(number "(\w+)"', sym, re.S)}
    kinds = {"J1": ("Connector_Generic", "Conn_01x22", 60.96, 88.9), "J2": ("Connector_Generic", "Conn_01x22", 116.84, 88.9),
             "J3": ("Connector_Generic", "Conn_02x08_Odd_Even", 180.34, 78.74)}
    for i in range(4): kinds[f"H{i+1}"] = ("Mechanical", "MountingHole", 165.1 + 12.7 * i, 127.0)
    libs = {(l, n): symbol(l, n) for l, n, _, _ in kinds.values()}
    root = uid("root"); out = []
    def label(text, x, y, right, key):
        out.append(f'(global_label "{text}" (shape passive) (at {x:.2f} {y:.2f} {0 if right else 180}) (effects (font (size 1.27 1.27)) (justify {"left" if right else "right"})) (uuid "{uid("l" + key)}"))')
    for ref, (l, n, x, y) in kinds.items():
        fp = PARTS[ref]; hidden = "(hide yes)"
        mech = ref[0] == "H"
        out.append(f'''(symbol (lib_id "{l}:{n}") (at {x} {y} 0) (unit 1) (exclude_from_sim no) (in_bom {"no" if mech else "yes"}) (on_board yes) (dnp no) (uuid "{uid(ref)}")
 (property "Reference" "{ref}" (at {x} {y - (5.08 if mech else 30.48 if ref != "J3" else 12.7)} 0) (effects (font (size 1.27 1.27))))
 (property "Value" "{fp[2]}" (at {x} {y + (5.08 if mech else 33.02 if ref != "J3" else 15.24)} 0) (effects (font (size 1.27 1.27))))
 (property "Footprint" "{fp[0]}:{fp[1]}" (at {x} {y} 0) {hidden} (effects (font (size 1.27 1.27))))
 (instances (project "{NAME}" (path "/{root}" (reference "{ref}") (unit 1)))))''')
        if mech: continue
        for num, (px, py, _) in pins(libs[l, n]).items():
            net, ax, ay = NETS[ref][int(num) - 1], x + px, y - py
            if net: label(net, ax, ay, px > 0, ref + num)
            else: out.append(f'(no_connect (at {ax:.2f} {ay:.2f}) (uuid "{uid("n" + ref + num)}"))')
            if ref != "J3":
                pin = (J1 if ref == "J1" else J2)[int(num) - 1]
                out.append(f'(text "{"GPIO" + pin if pin.isdigit() else pin}" (exclude_from_sim no) (at {ax + 7.62:.2f} {ay:.2f} 0) (effects (font (size 1.27 1.27)) (justify left)) (uuid "{uid("t" + ref + num)}"))')
            elif not int(num) % 2:
                out.append(f'(text "GND{int(num) // 2 - 1}" (exclude_from_sim no) (at {ax + 10.16:.2f} {ay:.2f} 0) (effects (font (size 1.27 1.27)) (justify left)) (uuid "{uid("t" + ref + num)}"))')
    body = "\n".join(out)
    with open(os.path.join(HERE, NAME + ".kicad_sch"), "w", encoding="utf-8", newline="\n") as f:
        f.write(f'''(kicad_sch (version 20250114) (generator "make_board.py") (generator_version "9.0") (uuid "{root}") (paper "A4")
(title_block (title "ESP32 logic analyzer - carrier board") (rev "B"))
(lib_symbols {" ".join(libs.values())})
{body}
(sheet_instances (path "/" (page "1"))))
''')

# ---------------------------------------------------------------- PCB
mm = pcbnew.FromMM
def at(x, y): return pcbnew.VECTOR2I(mm(OX + x), mm(OY + y))

def pcb():
    path = os.path.join(HERE, NAME + ".kicad_pcb")
    if os.path.exists(path): os.remove(path)
    b = pcbnew.CreateEmptyBoard()
    nets = {}
    for n in ["GND"] + [f"D{k}" for k in range(8)]:
        nets[n] = pcbnew.NETINFO_ITEM(b, n); b.Add(nets[n])
    tb = b.GetTitleBlock(); tb.SetTitle("ESP32 logic analyzer - carrier board"); tb.SetRevision("B")

    def line(layer, x1, y1, x2, y2, w):
        s = pcbnew.PCB_SHAPE(b, pcbnew.SHAPE_T_SEGMENT); s.SetLayer(layer); s.SetWidth(mm(w))
        s.SetStart(at(x1, y1)); s.SetEnd(at(x2, y2)); b.Add(s)
    def text(s, x, y, size=1.0, layer=pcbnew.F_SilkS, just=0, angle=0):
        t = pcbnew.PCB_TEXT(b); t.SetText(s); t.SetLayer(layer); t.SetPosition(at(x, y))
        t.SetTextSize(pcbnew.VECTOR2I(mm(size), mm(size))); t.SetTextThickness(mm(max(0.12, size * 0.15)))
        t.SetHorizJustify([pcbnew.GR_TEXT_H_ALIGN_CENTER, pcbnew.GR_TEXT_H_ALIGN_LEFT, pcbnew.GR_TEXT_H_ALIGN_RIGHT][just])
        t.SetTextAngleDegrees(angle); t.SetMirrored(layer == pcbnew.B_SilkS); b.Add(t)

    # outline with rounded corners
    r = 2.0; E = pcbnew.Edge_Cuts
    line(E, LEFT + r, TOP, RIGHT - r, TOP, 0.1); line(E, LEFT + r, BOTTOM, RIGHT - r, BOTTOM, 0.1)
    line(E, LEFT, TOP + r, LEFT, BOTTOM - r, 0.1); line(E, RIGHT, TOP + r, RIGHT, BOTTOM - r, 0.1)
    q = r * (1 - 2 ** -0.5)
    for a, m, z in [((LEFT, TOP + r), (LEFT + q, TOP + q), (LEFT + r, TOP)), ((RIGHT - r, TOP), (RIGHT - q, TOP + q), (RIGHT, TOP + r)),
                    ((RIGHT, BOTTOM - r), (RIGHT - q, BOTTOM - q), (RIGHT - r, BOTTOM)), ((LEFT + r, BOTTOM), (LEFT + q, BOTTOM - q), (LEFT, BOTTOM - r))]:
        s = pcbnew.PCB_SHAPE(b, pcbnew.SHAPE_T_ARC); s.SetLayer(E); s.SetWidth(mm(0.1)); s.SetArcGeometry(at(*a), at(*m), at(*z)); b.Add(s)

    place = {"J1": (0, 0), "J2": (ROWS, 0), "J3": (J3X, J3Y), **{f"H{i+1}": h for i, h in enumerate(HOLES)}}
    for ref, (lib, fpn, val) in PARTS.items():
        fp = pcbnew.FootprintLoad(os.path.join(SHARE, "footprints", lib + ".pretty"), fpn)
        if ref in ("J1", "J2"):  # the library model is 8.5 mm high, the sockets used are 5.7 mm
            ms = list(fp.Models()); fp.Models().clear()
            for m in ms:
                m.m_Scale = pcbnew.VECTOR3D(1, 1, 5.7 / 8.5)
                fp.Models().push_back(m) if hasattr(fp.Models(), "push_back") else fp.Models().append(m)
        fp.SetFPID(pcbnew.LIB_ID(lib, fpn)); fp.SetReference(ref); fp.SetValue(val)
        fp.SetPath(pcbnew.KIID_PATH("/" + uid(ref))); fp.SetPosition(at(*place[ref]))
        b.Add(fp)
        if ref[0] == "H": fp.Reference().SetVisible(False); continue
        fp.Reference().SetPosition(at(*{"J1": (0, -2.6), "J2": (ROWS, -2.6), "J3": (29.4, J3Y - 4)}[ref]))
        for pad in fp.Pads():
            n = NETS[ref][int(pad.GetNumber()) - 1]
            if not n:  # same name as in the schematic, so that the two can be compared
                n = f"unconnected-({ref}-Pin_{pad.GetNumber()}-Pad{pad.GetNumber()})"
                nets[n] = pcbnew.NETINFO_ITEM(b, n); b.Add(nets[n])
            pad.SetNet(nets[n])

    # J2: smaller courtyard towards J3. The ESP32-S3 board ends at about x = 26.9, the pins of J3 start at 27.8
    for g in b.FindFootprintByReference("J2").GraphicalItems():
        if g.GetLayer() == pcbnew.F_CrtYd:
            a, z = g.GetStart(), g.GetEnd(); lim = at(ROWS + 1.3, 0).x
            g.SetStart(pcbnew.VECTOR2I(min(a.x, lim), a.y)); g.SetEnd(pcbnew.VECTOR2I(min(z.x, lim), z.y))

    # J1/J2: the board ends 0.36 mm after pad 22 (enclosure wall), so the socket outline stops at the edge
    ylim = at(0, BOTTOM - 0.25).y
    for ref in ("J1", "J2"):
        fp = b.FindFootprintByReference(ref)
        for g in list(fp.GraphicalItems()):
            if g.GetLayer() != pcbnew.F_SilkS or g.GetClass() != "PCB_SHAPE": continue
            s_, e_ = g.GetStart(), g.GetEnd()
            if min(s_.y, e_.y) >= ylim: fp.Remove(g)
            elif s_.y > ylim: g.SetStart(pcbnew.VECTOR2I(s_.x, ylim))
            elif e_.y > ylim: g.SetEnd(pcbnew.VECTOR2I(e_.x, ylim))
    b.GetDesignSettings().m_CopperEdgeClearance = mm(0.3)  # usual minimum of PCB makers

    # J3: no arrow (no room next to J2, pin 1 has a square pad), and no outline outside the board
    j3 = b.FindFootprintByReference("J3"); limit = at(RIGHT - 0.4, 0).x
    for g in list(j3.GraphicalItems()):
        if g.GetLayer() != pcbnew.F_SilkS or g.GetClass() != "PCB_SHAPE": continue
        s, e = g.GetStart(), g.GetEnd()
        if min(s.x, e.x) >= limit or max(s.x, e.x) < at(J3X - 1, 0).x: j3.Remove(g)
        elif s.x > limit: g.SetStart(pcbnew.VECTOR2I(limit, s.y))
        elif e.x > limit: g.SetEnd(pcbnew.VECTOR2I(limit, e.y))

    # signals on the top side
    for k in range(8):
        pts = route(k)
        for a, z in zip(pts, pts[1:]):
            t = pcbnew.PCB_TRACK(b); t.SetLayer(pcbnew.F_Cu); t.SetWidth(mm(a[2])); t.SetNet(nets[f"D{k}"])
            t.SetStart(at(*a[:2])); t.SetEnd(at(*z[:2])); b.Add(t)
    # ground on both sides, joined by vias
    for x, y in [(15, 3), (18, 10), (6, 33), (12.7, 48), (30.5, 4), (30.5, 7.5), (30, 48), (38, 7), (38.5, 47.5)]:
        v = pcbnew.PCB_VIA(b); v.SetPosition(at(x, y)); v.SetDrill(mm(0.4)); v.SetWidth(mm(0.8)); v.SetNet(nets["GND"]); b.Add(v)
    def area(layers, pts, keepout):
        z = pcbnew.ZONE(b); ls = pcbnew.LSET()
        for l in layers: ls.AddLayer(l)
        z.SetLayerSet(ls); o = z.Outline(); o.NewOutline()
        for x, y in pts: o.Append(at(x, y))
        if keepout:
            z.SetIsRuleArea(True); z.SetDoNotAllowZoneFills(True); z.SetDoNotAllowTracks(True); z.SetDoNotAllowVias(True)
            z.SetDoNotAllowPads(False); z.SetDoNotAllowFootprints(False); z.SetZoneName("ANTENNA")
        else:
            z.SetNet(nets["GND"]); z.SetLocalClearance(mm(0.3)); z.SetMinThickness(mm(0.25)); z.SetZoneName("GND")
            z.SetThermalReliefGap(mm(0.4)); z.SetThermalReliefSpokeWidth(mm(0.5))
        b.Add(z)
    m = 0.5
    full = [(LEFT + m, TOP + m), (RIGHT - m, TOP + m), (RIGHT - m, BOTTOM - m), (LEFT + m, BOTTOM - m)]
    area([pcbnew.F_Cu, pcbnew.B_Cu], [(-1.5, TOP), (ROWS + 1.5, TOP), (ROWS + 1.5, -1.4), (-1.5, -1.4)], True)
    area([pcbnew.F_Cu, pcbnew.B_Cu], full, False)

    # silkscreen
    for i in range(22):
        name = f"{J1[i]} D{CHANNELS.index(J1[i])}" if J1[i] in CHANNELS else J1[i]
        text(name, 1.8, i * P, 0.8, just=1); text(J2[i], ROWS - 1.8, i * P, 0.8, just=2)
    for k, dy in ((0, -1.8), (7, 7 * P + 1.8)):
        text(f"D{k}", J3X - 0.2, J3Y + dy, 0.8); text("GND", J3X + 2.9, J3Y + dy, 0.8)
    text("ANTENNA END", ROWS / 2, -0.6, 0.9)
    text("ESP32-S3 N16R8", 12.7, 40.6, 1.3)
    # the two USB-C sockets of the ESP32-S3 board are about 12 mm apart
    text("USB", 7.1, 43.9, 1.2); text("POWER", 7.1, 45.7, 0.8)
    text("COM", 18.9, 43.9, 1.2); text("PC", 18.9, 45.7, 0.8)
    text("LOGIC IN", 33, 43.7, 1.0); text("3.3 V MAX", 33, 45.6, 1.0)
    text("Logic Analyzer carrier rev B", 14.2, 52.1, 0.8)
    text("github.com/wikischwemler-ops", 12.7, 44.6, 0.8, pcbnew.B_SilkS); text("Esp32_LogicAnalyzer", 12.7, 46, 0.8, pcbnew.B_SilkS)
    pcbnew.ZONE_FILLER(b).Fill(b.Zones())
    pcbnew.SaveBoard(path, b)

if __name__ == "__main__":
    schematic(); pcb(); print("ok")
