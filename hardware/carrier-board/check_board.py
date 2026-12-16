"""Checks every pin of the saved board against the wiring that is documented. Run with KiCad's Python."""
import os, pcbnew
b = pcbnew.LoadBoard(os.path.join(os.path.dirname(os.path.abspath(__file__)), "carrier-board.kicad_pcb"))
pad = {(f.GetReference(), p.GetNumber()): p for f in b.GetFootprints() for p in f.Pads()}
GPIO = {4: 4, 5: 5, 6: 6, 7: 7, 15: 8, 16: 9, 17: 10, 18: 11}  # GPIO -> pin of the left row, antenna end = 1
wires = 0
for k, (gpio, pin) in enumerate(GPIO.items()):
    assert pad["J1", str(pin)].GetNetname() == f"D{k}", (k, gpio)
    assert pad["J3", str(2 * k + 1)].GetNetname() == f"D{k}"
    assert pad["J3", str(2 * k + 2)].GetNetname() == "GND"
    on = [key for key, p in pad.items() if p.GetNetname() == f"D{k}"]
    assert len(on) == 2, on
    length = sum(t.GetLength() for t in b.GetTracks() if t.GetNetname() == f"D{k}") / 1e6
    print(f"D{k}: GPIO{gpio:<2} J1-{pin:<2} -> J3-{2*k+1:<2} ground J3-{2*k+2:<2} {length:.1f} mm"); wires += 1
gnd = sorted(f"{r}-{n}" for (r, n), p in pad.items() if p.GetNetname() == "GND")
assert {"J1-22", "J2-1", "J2-21", "J2-22"} <= set(gnd) and len(gnd) == 12, gnd
used = {f"J1-{p}" for p in GPIO.values()} | set(gnd)
for (r, n), p in pad.items():
    if r in ("J1", "J2") and f"{r}-{n}" not in used: assert p.GetNetname().startswith("unconnected-"), (r, n)
a, c = pad["J1", "1"].GetPosition(), pad["J2", "1"].GetPosition()
assert (c.x - a.x, c.y - a.y) == (25400000, 0)
edge = max(p.x for d in b.GetDrawings() if d.GetLayer() == pcbnew.Edge_Cuts for p in (d.GetStart(), d.GetEnd()))
assert abs(pad["J3", "1"].GetPosition().x + 13.28e6 - edge - 2e6) < 1e3  # front of J3 is 2 mm outside the board
for k in range(8):  # right-angle header: the pins further from its body form the upper row. Signals up, ground down.
    assert pad["J3", str(2 * k + 1)].GetPosition().x < pad["J3", str(2 * k + 2)].GetPosition().x
last = pad["J1", "22"].GetPosition()
assert (last.x - a.x, last.y - a.y) == (0, 53340000)  # seen from the top: antenna up, USB down, J3 on the right
assert all(min(t.GetStart().y, t.GetEnd().y) > a.y for t in b.GetTracks() if t.GetNetname().startswith("D"))  # no signal at the antenna
for f in b.GetFootprints():  # space for the SMA socket of the external antenna
    if f.GetReference() == "J3": assert f.GetBoundingBox(False).GetTop() - a.y > 12e6
print(f"ok: {wires} signals, {len(gnd)} ground pins, row spacing 25.4 mm")
