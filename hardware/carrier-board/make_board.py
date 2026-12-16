"""Generates the carrier board (KiCad 10): schematic and PCB from one pin table.

Run with KiCad's own Python:  "<KiCad>\\bin\\python.exe" make_board.py
All positions in mm, relative to pin 1 of socket J1 (x to the right, y down).
The board lies lengthwise: USB sockets on the left, antenna and box header on the right.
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
LEFT, RIGHT, TOP, BOTTOM = -57.0, 29.0, -9.3, 34.7
ROWS = 25.4            # distance between the pin rows of the ESP32-S3 board
OVERHANG = 2.0         # the box header sticks out this far, to end flush with the enclosure
J3X, J3Y = RIGHT + OVERHANG - 13.28, 12.7 - 3.5 * P   # pin 1 of the box header, centred between the rows
HOLES = [(-53, -5.3), (25, -5.3), (-53, 30.7), (25, 30.7)]

def route(k):
    """Corners of signal Dk: J1 pin, via, corner above the header, height of the header pin, header pin.
    The lines pass beside the antenna, not under it."""
    x, y = -(3 + k) * P, -7.5 + 0.7 * k
    down = J3X if k == 0 else J3X - 1.4 - 0.5 * (k - 1)
    return [(x, 0), (x, y), (down, y), (down, J3Y + k * P), (J3X, J3Y + k * P)]

OX, OY = 160.0, 80.0   # position on the sheet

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
(title_block (title "ESP32 logic analyzer - carrier board") (rev "A"))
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
    tb = b.GetTitleBlock(); tb.SetTitle("ESP32 logic analyzer - carrier board"); tb.SetRevision("A")

    def line(layer, x1, y1, x2, y2, w):
        s = pcbnew.PCB_SHAPE(b, pcbnew.SHAPE_T_SEGMENT); s.SetLayer(layer); s.SetWidth(mm(w))
        s.SetStart(at(x1, y1)); s.SetEnd(at(x2, y2)); b.Add(s)
    def text(s, x, y, size=1.0, layer=pcbnew.F_SilkS, just=0, angle=0):
        t = pcbnew.PCB_TEXT(b); t.SetText(s); t.SetLayer(layer); t.SetPosition(at(x, y))
        t.SetTextSize(pcbnew.VECTOR2I(mm(size), mm(size))); t.SetTextThickness(mm(max(0.12, size * 0.15)))
        t.SetHorizJustify([pcbnew.GR_TEXT_H_ALIGN_CENTER, pcbnew.GR_TEXT_H_ALIGN_LEFT, pcbnew.GR_TEXT_H_ALIGN_RIGHT][just])
        t.SetTextAngleDegrees(angle); t.SetMirrored(layer == pcbnew.B_SilkS); b.Add(t)

    # outline with rounded corners
    r = 3.0; E = pcbnew.Edge_Cuts
    line(E, LEFT + r, TOP, RIGHT - r, TOP, 0.1); line(E, LEFT + r, BOTTOM, RIGHT - r, BOTTOM, 0.1)
    line(E, LEFT, TOP + r, LEFT, BOTTOM - r, 0.1); line(E, RIGHT, TOP + r, RIGHT, BOTTOM - r, 0.1)
    q = r * (1 - 2 ** -0.5)
    for a, m, z in [((LEFT, TOP + r), (LEFT + q, TOP + q), (LEFT + r, TOP)), ((RIGHT - r, TOP), (RIGHT - q, TOP + q), (RIGHT, TOP + r)),
                    ((RIGHT, BOTTOM - r), (RIGHT - q, BOTTOM - q), (RIGHT - r, BOTTOM)), ((LEFT + r, BOTTOM), (LEFT + q, BOTTOM - q), (LEFT, BOTTOM - r))]:
        s = pcbnew.PCB_SHAPE(b, pcbnew.SHAPE_T_ARC); s.SetLayer(E); s.SetWidth(mm(0.1)); s.SetArcGeometry(at(*a), at(*m), at(*z)); b.Add(s)

    place = {"J1": (0, 0), "J2": (0, ROWS), "J3": (J3X, J3Y), **{f"H{i+1}": h for i, h in enumerate(HOLES)}}
    for ref, (lib, fpn, val) in PARTS.items():
        fp = pcbnew.FootprintLoad(os.path.join(SHARE, "footprints", lib + ".pretty"), fpn)
        fp.SetFPID(pcbnew.LIB_ID(lib, fpn)); fp.SetReference(ref); fp.SetValue(val)
        fp.SetPath(pcbnew.KIID_PATH("/" + uid(ref))); fp.SetPosition(at(*place[ref]))
        if ref in ("J1", "J2"): fp.SetOrientationDegrees(-90)
        b.Add(fp)
        if ref[0] == "H": fp.Reference().SetVisible(False); continue
        fp.Reference().SetPosition(at(*{"J1": (3.2, 0), "J2": (3.2, ROWS), "J3": (J3X + 1.27, J3Y - 2.6)}[ref]))
        fp.Reference().SetTextAngleDegrees(0); fp.Reference().SetKeepUpright(True)
        for pad in fp.Pads():
            n = NETS[ref][int(pad.GetNumber()) - 1]
            if not n:  # same name as in the schematic, so that the two can be compared
                n = f"unconnected-({ref}-Pin_{pad.GetNumber()}-Pad{pad.GetNumber()})"
                nets[n] = pcbnew.NETINFO_ITEM(b, n); b.Add(nets[n])
            pad.SetNet(nets[n])

    # the part of the header outside the board cannot be printed: end its outline before the edge
    j3 = b.FindFootprintByReference("J3"); limit = at(RIGHT - 0.4, 0).x
    for g in list(j3.GraphicalItems()):
        if g.GetLayer() != pcbnew.F_SilkS or g.GetClass() != "PCB_SHAPE": continue
        s, e = g.GetStart(), g.GetEnd()
        if min(s.x, e.x) >= limit: j3.Remove(g)
        elif s.x > limit: g.SetStart(pcbnew.VECTOR2I(limit, s.y))
        elif e.x > limit: g.SetEnd(pcbnew.VECTOR2I(limit, e.y))

    # signals: short piece on the bottom, then the top side up to the header
    for k in range(8):
        pts = route(k)
        for i, (a, z) in enumerate(zip(pts, pts[1:])):
            if a == z: continue
            t = pcbnew.PCB_TRACK(b); t.SetLayer(pcbnew.B_Cu if i == 0 else pcbnew.F_Cu); t.SetWidth(mm(0.25)); t.SetNet(nets[f"D{k}"])
            t.SetStart(at(*a)); t.SetEnd(at(*z)); b.Add(t)
        v = pcbnew.PCB_VIA(b); v.SetPosition(at(*pts[1])); v.SetDrill(mm(0.3)); v.SetWidth(mm(0.6)); v.SetNet(nets[f"D{k}"]); b.Add(v)
    # ground on both sides, joined by vias
    for x, y in [(-45, -5), (-32, -5), (20, -6), (-45, 28.4), (-30, 28.4), (-12, 28.4), (4, 28.4), (13, 28.4), (-44, 12.7), (-30, 17), (-2, 12.7)]:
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
    area([pcbnew.F_Cu, pcbnew.B_Cu], [(1.4, -1.5), (12, -1.5), (12, ROWS + 1.5), (1.4, ROWS + 1.5)], True)
    area([pcbnew.F_Cu, pcbnew.B_Cu], full, False)

    # silkscreen
    for i in range(22):
        text(J1[i], -i * P, 1.8, 0.8, just=2, angle=90); text(J2[i], -i * P, ROWS - 1.8, 0.8, just=1, angle=90)
    for k in range(8): text(f"D{k} GND{k}", J3X - 2.8, J3Y + k * P, 0.8, just=2)
    # the two USB-C sockets of the ESP32-S3 board are about 12 mm apart
    text("USB", -51, 6.8, 1.2); text("POWER", -51, 8.7, 0.8)
    text("COM", -51, 17.4, 1.2); text("PC", -51, 19.3, 0.8)
    text("ESP32-S3", -22, 11.5, 2.0); text("N16R8 board", -22, 14.5, 1.2)
    text("ANTENNA", 0.2, 12.7, 1.0, angle=90)
    text("LOGIC IN  3.3 V MAX", 7.5, 31.4, 1.6)
    text("ESP32 Logic Analyzer", -33, 30.6, 1.2); text("Carrier board rev A", -33, 32.6, 0.9)
    text("github.com/wikischwemler-ops/Esp32_LogicAnalyzer", -14, 31.5, 1.0, pcbnew.B_SilkS)
    pcbnew.ZONE_FILLER(b).Fill(b.Zones())
    pcbnew.SaveBoard(path, b)

if __name__ == "__main__":
    schematic(); pcb(); print("ok")
