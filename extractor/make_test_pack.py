#!/usr/bin/env python3
"""Generate a fully synthetic, valid Bilewater level pack (no Silksong data) for testing the mod.

usage: python make_test_pack.py --out <pack dir> [--no-audio]

Three rooms mimicking Bilewater's topology:
  Shadow_01  entry room: left1 -> Aqueduct_04 (the entry gate, external), right1 -> Shadow_02/left1
  Shadow_02  platforms, spikes, a maggot pool, a clean-water basin, one or more enemies of every type in SPEC
  Shadow_18  Groal arena: maggot pool, camera lock, gauntlet waves 0..4, boss Swamp Shaman, left1 -> Shadow_02/right1
Rooms are drawn with coloured rectangles (PNG). No actors folder: the mod uses placeholder boxes.
Two short synthetic tones are written as the 'area' and 'boss' music (PCM16 WAV) unless --no-audio.
"""
import argparse
import math
import os
import shutil
import struct
import sys
import wave

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from PIL import Image  # noqa: E402

from bwx import pack as P  # noqa: E402
from bwx.sprites import PngWriter  # noqa: E402

PPU = 8.0                      # pixels per unit of the rectangle sprites (small files)

COL_BG = (24, 38, 30, 255)
COL_GROUND = (86, 70, 44, 255)
COL_WALL = (66, 56, 40, 255)
COL_PLAT = (120, 96, 60, 255)
COL_MAGGOT = (150, 170, 40, 150)
COL_WATER = (60, 120, 200, 140)
COL_SPIKE = (200, 200, 210, 255)


class Room:
    def __init__(self, name, w, h):
        self.name = name
        self.w, self.h = float(w), float(h)
        self.boxes = []        # (x0, y0, x1, y1, role, color, damage)
        self.gates = []
        self.enemies = []
        self.boss = None
        self.traps = []        # level["traps"] (docs/TRAPS.md), room coordinates
        self.art = []          # (x0, y0, x1, y1, color, name, path): extra sprites with a hierarchy path (trap art)

    def trap(self, typ, path, x, y, rot=0.0, links=(), **params):
        self.traps.append({"type": typ, "path": path, "x": x, "y": y, "rot": rot,
                           "params": {k: float(v) for k, v in params.items()}, "links": list(links)})

    def breakable_wall(self, path, x0, y0, x1, y1, hits=3, secret=True, color=(120, 92, 60, 255)):
        """A breakable wall (bwx/traps.py format): its solid lives in the trap, its art under its path."""
        pts = [[x0, y0], [x1, y0], [x1, y1], [x0, y1]]
        self.trap("breakable_wall", path, (x0 + x1) / 2, (y0 + y1) / 2, hits=hits, secret=1 if secret else 0,
                  persist=1 if secret else 0, minX=x0, minY=y0, maxX=x1, maxY=y1)
        t = self.traps[-1]
        t["solid"] = [{"shape": "poly", "points": pts, "trigger": False, "role": "terrain", "damage": 1,
                       "path": path + "/Hero Solid"}]
        t["sprite_paths"] = [path]
        self.art.append((x0, y0, x1, y1, color, "breakable_wall", path + "/wall_art"))

    def solid(self, x0, y0, x1, y1, color=COL_GROUND):
        self.boxes.append((x0, y0, x1, y1, "terrain", color, 1))

    def trigger(self, x0, y0, x1, y1, role, color=None, damage=1):
        self.boxes.append((x0, y0, x1, y1, role, color, damage))

    def gate(self, name, x, y, w, h, target, entry, rx, ry, facing_right):
        self.gates.append({"name": name, "x": x, "y": y, "w": w, "h": h, "targetScene": target, "entryPoint": entry,
                           "respawnX": rx, "respawnY": ry, "respawnFacingRight": facing_right})

    def enemy(self, typ, x, y, facing_right=False, wave=-1, path=None):
        e = {"type": typ, "path": path or typ, "x": x, "y": y, "facingRight": facing_right, "wave": wave}
        self.enemies.append(e)
        return e

    def shell(self, left_gap=None, right_gap=None, thickness=1.0):
        """Walls and ceiling; gaps are (y0, y1) openings for gates."""
        t = thickness
        self.solid(0, self.h - t, self.w, self.h, COL_WALL)                      # ceiling
        for x0, gap in ((0.0, left_gap), (self.w - t, right_gap)):
            if gap is None:
                self.solid(x0, 0, x0 + t, self.h - t, COL_WALL)
            else:
                self.solid(x0, gap[1], x0 + t, self.h - t, COL_WALL)                # wall above the opening

    def level(self, writer):
        sprites = [self._rect_sprite(writer, 0, 0, self.w, self.h, COL_BG, "background", z=8.0, order=-100)]
        cols = []
        for x0, y0, x1, y1, role, color, dmg in self.boxes:
            pts = [[x0, y0], [x1, y0], [x1, y1], [x0, y1]]
            cols.append({"shape": "poly", "points": pts, "trigger": role != "terrain", "role": role, "damage": dmg,
                         "path": f"{role}_{len(cols)}"})
            if color is not None:
                sprites.append(self._rect_sprite(writer, x0, y0, x1, y1, color, role,
                                                 z=-0.5 if role in ("maggot", "water") else 0.0,
                                                 order=5 if role in ("maggot", "water") else 0))
        for x0, y0, x1, y1, color, name, path in self.art:
            sp = self._rect_sprite(writer, x0, y0, x1, y1, color, name, order=1)
            sp["path"] = path
            sprites.append(sp)
        return {"name": self.name, "width": self.w, "height": self.h, "music": "area", "sprites": sprites,
                "colliders": cols, "gates": self.gates, "enemies": self.enemies, "boss": self.boss,
                "traps": self.traps}

    @staticmethod
    def _rect_sprite(writer, x0, y0, x1, y1, color, name, z=0.0, order=0):
        w, h = max(1, int(round((x1 - x0) * PPU))), max(1, int(round((y1 - y0) * PPU)))
        img = Image.new("RGBA", (w, h), color)
        if name not in ("background", "maggot", "water"):       # a lighter top edge so surfaces read well
            top = Image.new("RGBA", (w, max(1, int(PPU / 4))), tuple(min(255, c + 40) for c in color[:3]) + (255,))
            img.paste(top, (0, 0))
        png = writer.write(img, name)
        return {"png": png, "path": name, "x": (x0 + x1) / 2, "y": (y0 + y1) / 2, "z": z, "rot": 0.0, "sx": 1.0,
                "sy": 1.0, "ppu": PPU, "pivotX": 0.5, "pivotY": 0.5, "sortingLayer": "Default", "order": order,
                "color": None, "flipX": False, "flipY": False}


def shadow_01():
    r = Room("Shadow_01", 48, 24)
    r.shell(left_gap=(2, 8), right_gap=(2, 8))
    r.solid(0, 0, 48, 2)                                                        # floor, surface y = 2
    r.solid(14, 7, 22, 7.6, COL_PLAT)
    r.solid(28, 11, 36, 11.6, COL_PLAT)
    r.solid(38, 15, 44, 15.6, COL_PLAT)
    r.gate("left1", 0.5, 5.0, 1.0, 6.0, "Aqueduct_04", "right1", 3.0, 3.0, True)    # entry gate (external)
    r.gate("right1", 47.5, 5.0, 1.0, 6.0, "Shadow_02", "left1", 45.0, 3.0, False)
    r.enemy("Bloat Roach", 20.0, 14.0, False)
    r.enemy("Bloat Roach", 33.0, 18.0, True, path="Bloat Roach (1)")
    return r


def shadow_02():
    r = Room("Shadow_02", 64, 28)
    r.shell(left_gap=(4, 9), right_gap=(4, 9))
    r.solid(0, 0, 24, 4)                                                        # left ground, surface 4
    r.solid(24, 0, 40, 1)                                                       # maggot pool bottom
    r.trigger(24, 1, 40, 3.5, "maggot", COL_MAGGOT)
    r.solid(40, 0, 44, 4)
    r.solid(44, 0, 50, 2)                                                       # clean-water basin bottom
    r.trigger(44, 2, 50, 3.6, "water", COL_WATER)
    r.solid(50, 0, 64, 4)
    r.trigger(54, 4, 57, 4.6, "spikes", COL_SPIKE, damage=1)
    r.solid(8, 8, 14, 8.5, COL_PLAT)
    r.solid(28, 8, 36, 8.5, COL_PLAT)                                           # over the pool
    r.solid(46, 12, 52, 12.5, COL_PLAT)
    r.solid(18, 15, 24, 15.5, COL_PLAT)
    r.gate("left1", 0.5, 6.5, 1.0, 5.0, "Shadow_01", "right1", 3.0, 5.0, True)
    r.gate("right1", 63.5, 6.5, 1.0, 5.0, "Shadow_18", "left1", 61.0, 5.0, False)
    r.enemy("Swamp Muckman", 20.0, 4.5, False)
    r.enemy("Swamp Muckman Tall", 12.0, 4.5, True)
    r.enemy("Swamp Mosquito", 30.0, 13.0, False)
    r.enemy("Swamp Mosquito", 40.0, 16.0, True, path="Swamp Mosquito (1)")
    r.enemy("Swamp Goomba", 16.0, 4.4, True)
    r.enemy("Bloat Roach", 48.0, 18.0, False)
    r.enemy("Dustroach Pollywog", 32.0, 2.2, False)
    r.enemy("Swamp Drifter", 22.0, 21.0, False)
    # traps (docs/TRAPS.md): a tripwire before the spikes fires a ceiling and a wall stake shooter; a spike ball
    # swings over the maggot pool when the hero is on the platforms; a crumbling stepping stone
    folder = "Trap Hall/Swamp Stake Shooter Folder"
    r.trap("tripwire", "Trap Hall/Swamp Trap Wire", 51.5, 5.5, links=[folder],
           minX=51.4, minY=4.0, maxX=51.6, maxY=7.0, delay=0.1, cameraMargin=6.0, linkFrom=0)
    r.trap("stake_shooter", folder + "/Swamp Stake Shooter", 55.5, 26.6, 270.0, slots=3,
           s0x=54.6, s0y=26.6, s1x=55.5, s1y=26.6, s2x=56.4, s2y=26.6, angle=270, appear=0.65, spread=2, speed=30,
           damage=1)
    r.trap("stake_shooter", folder + "/Swamp Stake Shooter (1)", 62.6, 6.5, 180.0, slots=0, angle=180,
           appear=0.65, spread=2, speed=30, damage=1)
    r.trap("spike_ball", "stake_trap_swing_repeater", 32.0, 26.0, length=15, angle=0, radius=1.4, damage=2,
           antic=1.3, ramp=2.75, omega=140, sweep=180)
    r.trap("crumble_plat", "moss_crumble_plat", 16.0, 11.75, minX=14.5, minY=11.5, maxX=17.5, maxY=12.0)
    # a secret breakable wall at the left end of the high platform (an alcove behind it, nothing on the main path)
    r.breakable_wall("Breakable Wall", 18.6, 15.5, 19.2, 19.0, hits=3, secret=True)
    return r


def shadow_18():
    r = Room("Shadow_18", 60, 30)
    r.shell(left_gap=(4, 9), right_gap=None)
    r.solid(0, 0, 18, 4)
    r.solid(18, 0, 42, 1)                                                       # arena pool bottom
    r.trigger(18, 1, 42, 3.5, "maggot", COL_MAGGOT)
    r.solid(42, 0, 60, 4)
    r.solid(26, 9, 34, 9.5, COL_PLAT)
    r.solid(6, 10, 12, 10.5, COL_PLAT)
    r.solid(48, 10, 54, 10.5, COL_PLAT)
    r.solid(22, 16, 38, 16.5, COL_PLAT)
    r.trigger(1, 0, 59, 29, "camera")                                           # arena camera lock
    r.gate("left1", 0.5, 6.5, 1.0, 5.0, "Shadow_02", "right1", 3.0, 5.0, True)
    waves = [
        ["Swamp Muckman", "Swamp Muckman (1)"],
        ["Swamp Muckman Tall", "Swamp Muckman Tall (1)"],
        ["Swamp Mosquito", "Swamp Mosquito (1)", "Swamp Mosquito (2)"],
        ["Swamp Muckman (2)", "Swamp Muckman Tall"],
        ["Swamp Mosquito", "Swamp Mosquito (1)", "Swamp Muckman Tall"],
    ]
    spots = [(14.0, 4.5), (46.0, 4.5), (24.0, 12.0), (36.0, 12.0), (30.0, 18.0)]
    for wi, names in enumerate(waves):
        for k, nm in enumerate(names):
            x, y = spots[(wi + k) % len(spots)]
            typ = nm.split(" (")[0]
            r.enemy(typ, x, y, x < 30, wave=wi, path=f"Battle Scene/Wave {wi + 1}/{nm}")
    r.boss = {"type": "Swamp Shaman", "path": "Battle Scene/Wave 6 - Boss/Swamp Shaman", "x": 30.0, "y": 2.0,
              "facingRight": False, "wave": 5}
    return r


def tone_wav(path, freqs, seconds=2.0, rate=22050):
    n = int(seconds * rate)
    frames = bytearray()
    for i in range(n):
        t = i / rate
        v = sum(math.sin(2 * math.pi * f * t) for f in freqs) / len(freqs)
        env = min(1.0, i / 2000.0, (n - i) / 2000.0)
        frames += struct.pack("<h", int(v * env * 9000))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(bytes(frames))


def make(out, audio=True):
    os.makedirs(out, exist_ok=True)
    for sub in ("scenes", "audio", "actors"):
        p = os.path.join(out, sub)
        if os.path.isdir(p):
            shutil.rmtree(p)
    rooms = [shadow_01(), shadow_02(), shadow_18()]
    for r in rooms:
        folder = os.path.join(out, "scenes", r.name)
        writer = PngWriter(os.path.join(folder, "sprites"), "sprites")
        P.dump_json(os.path.join(folder, "level.json"), r.level(writer), indent=1)
    music = {}
    if audio:
        tone_wav(os.path.join(out, "audio", "area.wav"), [220.0, 277.2, 329.6])
        tone_wav(os.path.join(out, "audio", "boss.wav"), [146.8, 174.6, 220.0])
        music = {"area": "audio/area.wav", "boss": "audio/boss.wav"}
    else:
        for r in rooms:          # no music keys -> level.music must be null
            lp = os.path.join(out, "scenes", r.name, "level.json")
            import json
            with open(lp, encoding="utf-8") as fh:
                lv = json.load(fh)
            lv["music"] = None
            P.dump_json(lp, lv, indent=1)
    P.dump_json(os.path.join(out, "pack.json"),
                P.manifest([r.name for r in rooms], music, "make_test_pack", "synthetic test pack (no Silksong data)"),
                indent=1)
    return [r.name for r in rooms]


def main(argv=None):
    ap = argparse.ArgumentParser(description="Generate a synthetic Bilewater test pack.")
    ap.add_argument("--out", required=True, help="pack folder to (re)create")
    ap.add_argument("--no-audio", action="store_true", help="do not write the synthetic music tones")
    a = ap.parse_args(argv)
    scenes = make(a.out, audio=not a.no_audio)
    print(f"Test pack with {len(scenes)} scenes written to {a.out}: {', '.join(scenes)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
