"""Generate Brownout Brigade's original nonmusical mono sound effects.

Only Python's standard library and deterministic, shaped noise are used.
No recorded material, samples, speech, music or external asset downloads.
Run: python art/build_sounds.py
"""
from pathlib import Path
import math
import random
import struct
import wave

RATE = 22050
OUTPUT = Path(__file__).resolve().parents[1] / "src/Rts.Godot/Assets/Sounds"

# Duration, seed, and layers: (start, length, attack, decay, low-pass Hz,
# high-pass Hz, gain). Broad-band mechanical textures rather than music.
SOUNDS = {
    "rifle": (.22, 111, [(0, .075, .001, .018, 6500, 500, .9), (.075, .07, .001, .018, 6000, 450, .78), (.15, .07, .001, .018, 5500, 450, .68)]),
    "rocket": (.48, 112, [(0, .09, .002, .027, 1800, 80, .85), (.02, .43, .035, .15, 4000, 350, .76)]),
    "cannon": (.52, 113, [(0, .11, .001, .038, 5300, 160, .95), (.004, .51, .006, .16, 390, 35, 1.3)]),
    "flak": (.29, 114, [(0, .13, .001, .037, 8000, 1100, .85), (.08, .18, .002, .055, 2300, 200, .68)]),
    "bomb": (.85, 115, [(0, .16, .002, .05, 4800, 150, .9), (.01, .83, .008, .23, 300, 28, 1.45), (.1, .65, .012, .18, 1000, 70, .55)]),
    "building_destroyed": (.77, 116, [(0, .25, .006, .07, 1100, 75, .9), (.09, .30, .006, .08, 2100, 320, .8), (.26, .50, .012, .15, 480, 40, 1.15)]),
    "building_placed": (.31, 117, [(0, .17, .004, .045, 440, 70, .85), (.16, .14, .002, .037, 3600, 800, .53)]),
    "unit_ready": (.27, 118, [(0, .11, .005, .037, 3400, 850, .58), (.11, .16, .009, .055, 5700, 1700, .55)]),
    "order": (.11, 119, [(0, .11, .002, .027, 3900, 900, .5)]),
    "low_power": (.46, 120, [(0, .21, .018, .09, 420, 45, .65), (.24, .22, .018, .09, 310, 35, .65)]),
    "base_attack": (.45, 121, [(0, .12, .002, .04, 4100, 500, .67), (.16, .12, .002, .04, 4100, 500, .67), (.32, .13, .002, .04, 3300, 350, .67)]),
    "victory": (.64, 122, [(0, .21, .013, .065, 1200, 250, .65), (.13, .51, .045, .16, 5500, 1200, .68)]),
    "defeat": (.65, 123, [(0, .24, .008, .07, 1100, 90, .7), (.09, .56, .035, .18, 280, 30, .85)]),
    # Original nonmusical mechanical textures; distinct temporal envelopes.
    "building_ready": (.36, 124, [(0, .12, .003, .04, 650, 70, .8), (.14, .22, .007, .07, 5000, 1400, .7)]),
    "not_enough_cash": (.22, 125, [(0, .22, .004, .055, 500, 45, .85)]),
    "power_restored": (.46, 126, [(0, .46, .065, .20, 3800, 300, .65), (.22, .24, .012, .075, 6000, 1300, .55)]),
    "mission_goal_changed": (.52, 127, [(0, .17, .005, .06, 1800, 200, .6), (.20, .32, .02, .1, 2600, 400, .65)]),
    "miner_attack": (.68, 128, [(0, .30, .014, .11, 650, 80, .9), (.34, .34, .014, .12, 900, 160, .9)]),
}

def low_pass_alpha(frequency):
    return 1 - math.exp(-2 * math.pi * frequency / RATE)

def generate(duration, seed, layers):
    out = [0.0] * round(duration * RATE)
    rng = random.Random(seed)
    for start, length, attack, decay, cutoff, floor, gain in layers:
        begin = round(start * RATE)
        count = min(round(length * RATE), len(out) - begin)
        lo = dc = 0.0
        a = low_pass_alpha(cutoff)
        b = low_pass_alpha(floor)
        for i in range(count):
            t = i / RATE
            noise = rng.uniform(-1, 1)
            lo += a * (noise - lo)
            dc += b * (lo - dc)
            # Click-free ends; the final milliseconds explicitly ramp to zero.
            env = min(1.0, t / attack) * math.exp(-t / decay) * min(1.0, (count - 1 - i) / (RATE * .005))
            out[begin + i] += (lo - dc) * env * gain
    peak = max(abs(x) for x in out) or 1
    scale = min(1.0, .82 / peak)
    return b"".join(struct.pack("<h", int(x * scale * 32767)) for x in out)

def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    for name, (duration, seed, layers) in SOUNDS.items():
        with wave.open(str(OUTPUT / (name + ".wav")), "wb") as f:
            f.setnchannels(1)
            f.setsampwidth(2)
            f.setframerate(RATE)
            f.writeframes(generate(duration, seed, layers))
    print(f"Generated {len(SOUNDS)} original effects, {sum(p.stat().st_size for p in OUTPUT.glob('*.wav'))} bytes")

if __name__ == "__main__":
    main()
