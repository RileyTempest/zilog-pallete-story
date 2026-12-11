#!/usr/bin/env python3
"""
DRIP STORIES: standalone pygame port of DripStorySynth.cs + the Lofi/Transparent shaders.

    pip install pygame
    python drip_stories.py

Three threads run side by side. Each is a conserved-mass sim:
    reservoir -> beads -> film (trail) -> scab (frozen) -> pool -> (recycle) -> reservoir
Under each thread is an event tape (drip / merge / scab / land) so you can SEE the rhythm,
plus a live "signature": tempo, feel (metronome / swung / rain) and merges-per-drip.

Keys
    1 2 3 / TAB   select thread          S     next story preset for selected thread
    UP / DOWN     select knob            LEFT / RIGHT   turn knob
    R             reset selected         A     reset all
    SPACE         pause                  ESC   quit
"""
import math
import os
import random
import statistics
import sys

import pygame

# ------------------------------------------------------------------ sim constants (same as the C#)
N = 256
MAX = 96
BEAD_RADIUS = 0.012
ABSORB_RADIUS = 0.04
ABSORB_RATE = 2.0
NUCLEATE_MASS = 0.04
BEAD_SPACING = 0.06
LUBRICATION = 0.8
SCAB_DRAG = 1.5
FREEZE_STIFF = 6.0

KNOBS = ["viscosity", "coagulation", "delta", "jitter", "grip", "shedding", "hill"]
RANGES = {
    "viscosity": (0.1, 5.0), "coagulation": (0.0, 1.0), "delta": (0.05, 5.0),
    "jitter": (0.0, 1.0), "grip": (0.3, 6.0), "shedding": (0.0, 1.0), "hill": (0.1, 4.0),
}

DRIP, MERGE, SCAB, LAND = 0, 1, 2, 3
LANES = ["drip", "merge", "scab", "land"]

# Presets: knobs are copied from DripStorySynth.cs. Title / motif / palette are new.
PRESETS = {
    "squid": dict(
        title="SQUID INK  /  QUILL DROPPER",
        motif="staccato. thin ink, almost no trail, clean beads",
        knobs=dict(viscosity=0.55, coagulation=0.05, delta=0.35, jitter=0.15, grip=1.10, shedding=0.15, hill=1.45),
        bg=(8, 8, 15), track=(30, 28, 44), fluid=(168, 140, 235), scab=(70, 52, 120), pool=(120, 98, 190),
    ),
    "web": dict(
        title="DEWY SPIDERWEB  /  BLOOD",
        motif="pearls on a string. big fish eat little fish",
        knobs=dict(viscosity=1.65, coagulation=0.32, delta=0.55, jitter=0.35, grip=1.60, shedding=0.65, hill=0.95),
        bg=(10, 6, 7), track=(40, 26, 28), fluid=(240, 40, 52), scab=(92, 14, 20), pool=(190, 28, 38),
    ),
    "salt": dict(
        title="SALT PAN  /  EVAPORATION",
        motif="tempo decays into crust. the thread keeps the record",
        knobs=dict(viscosity=1.20, coagulation=0.85, delta=0.65, jitter=0.55, grip=1.40, shedding=0.35, hill=0.85),
        bg=(8, 12, 16), track=(30, 40, 48), fluid=(120, 205, 235), scab=(232, 232, 218), pool=(90, 160, 190),
    ),
    "noodle": dict(
        title="ALKALINE NOODLE  /  BRINE",
        motif="slow honey. a long held breath",
        knobs=dict(viscosity=2.60, coagulation=0.18, delta=0.80, jitter=0.20, grip=2.10, shedding=0.50, hill=0.70),
        bg=(14, 10, 5), track=(48, 38, 22), fluid=(238, 176, 70), scab=(120, 78, 22), pool=(196, 140, 52),
    ),
}
STORY_ORDER = ["squid", "web", "salt", "noodle"]


def cbrt(x):
    return max(x, 0.0) ** (1.0 / 3.0)


def cell(y):
    return max(0, min(N - 1, int(y * N)))


class Bead:
    __slots__ = ("y", "m", "v", "age", "moving", "active")

    def __init__(self, y, m, moving=False):
        self.y, self.m, self.v, self.age = y, m, 0.0, 0.0
        self.moving, self.active = moving, True


class Sim:
    def __init__(self, story, seed=None):
        self.rng = random.Random(seed)
        self.total = 60.0
        self.pulse_mass = 0.5
        self.recycle = True
        self.recycle_rate = 0.6
        self.set_story(story)
        self.reset()

    def set_story(self, key):
        self.story = key
        self.k = dict(PRESETS[key]["knobs"])

    def reset(self):
        self.beads = []
        self.film = [0.0] * N
        self.scab = [0.0] * N
        self.reservoir = self.total
        self.pool = 0.0
        self.pulse_timer = 0.0
        self.nuc_timer = 0.0
        self.t = 0.0
        self.events = []  # (time, kind, mass)

    # ---- events
    def emit(self, kind, mass):
        self.events.append((self.t, kind, mass))

    # ---- helpers on the film / scab fields
    def absorb(self, y0, y1, frac):
        c0, c1 = cell(min(y0, y1)), cell(max(y0, y1))
        s = 0.0
        f = self.film
        for c in range(c0, c1 + 1):
            t = f[c] * frac
            f[c] -= t
            s += t
        return s

    def peek_density(self, y0, y1):
        c0, c1 = cell(min(y0, y1)), cell(max(y0, y1))
        s = sum(self.film[c0:c1 + 1])
        return s / (c1 - c0 + 1) * N

    @staticmethod
    def deposit(arr, y0, y1, mass):
        c0, c1 = cell(min(y0, y1)), cell(max(y0, y1))
        each = mass / (c1 - c0 + 1)
        for c in range(c0, c1 + 1):
            arr[c] += each

    @staticmethod
    def radius(m):
        return max(0.003, BEAD_RADIUS * cbrt(m))

    def mass_totals(self):
        return (self.reservoir, sum(b.m for b in self.beads if b.active),
                sum(self.film), sum(self.scab), self.pool)

    # ---- step
    def step(self, dt):
        k = self.k
        self.t += dt

        self.pulse_timer -= dt
        if self.pulse_timer <= 0.0:
            self.pulse()
            j = 1.0 + self.rng.uniform(-k["jitter"], k["jitter"])
            self.pulse_timer = max(0.02, k["delta"] * j)

        hard = 1.0 - math.exp(-k["coagulation"] * 0.4 * dt)
        if hard > 0.0:
            f, s = self.film, self.scab
            for c in range(N):
                h = f[c] * hard
                f[c] -= h
                s[c] += h

        if self.recycle and self.pool > 0.0:
            back = min(self.pool, self.recycle_rate * dt)
            self.pool -= back
            self.reservoir += back

        for b in self.beads:
            if b.active:
                self.update_bead(b, dt)

        self.merge_pass()

        self.nuc_timer -= dt
        if self.nuc_timer <= 0.0:
            self.nuc_timer = 0.12
            self.nucleate()

        self.beads = [b for b in self.beads if b.active]
        cutoff = self.t - 40.0
        if self.events and self.events[0][0] < cutoff:
            self.events = [e for e in self.events if e[0] >= cutoff]

    def update_bead(self, b, dt):
        k = self.k
        y, m, v, age, moving = b.y, b.m, b.v, b.age, b.moving

        age += dt
        stiff = 1.0 + k["coagulation"] * age * 1.5
        if stiff >= FREEZE_STIFF:
            b.y, b.m = y, m
            self.freeze(b)
            return

        # hysteresis: needs `grip` to release, lets go of the thread's hold below 40% of it
        if moving and m < k["grip"] * 0.4:
            moving, v = False, 0.0
        elif (not moving) and m >= k["grip"]:
            moving = True
            self.emit(DRIP, m)

        r = self.radius(m)

        if moving:
            c = cell(y)
            wet = min(LUBRICATION * self.peek_density(y - 2 * r, y), 3.0)
            drag = 1.0 + SCAB_DRAG * min(self.scab[c] * N, 20.0)
            target = k["hill"] * 0.6 * cbrt(m) * (1.0 + wet) / (k["viscosity"] * stiff * drag)
            v += (target - v) * (1.0 - math.exp(-dt * 6.0))

            old_y = y
            y -= v * dt

            got = self.absorb(y - 2 * r, y - 0.3 * r, 1.0 - math.exp(-dt * 12.0))
            if got > 0.0:
                age *= m / (m + got)
                m += got

            kk = k["shedding"] * 2.5 * k["viscosity"] / (1.0 + k["viscosity"])
            dm = m * (1.0 - math.exp(-kk * (old_y - y)))
            if dm > 0.0:
                m -= dm
                self.deposit(self.film, y + 0.3 * r, y + 1.5 * r, dm)
        else:
            got = self.absorb(y - ABSORB_RADIUS, y + ABSORB_RADIUS, 1.0 - math.exp(-ABSORB_RATE * dt))
            if got > 0.0:
                age *= m / (m + got)
                m += got

        b.y, b.m, b.v, b.age, b.moving = y, m, v, age, moving
        if y <= 0.0:
            self.land(b)

    def pulse(self):
        m = min(self.pulse_mass, self.reservoir)
        if m <= 1e-5:
            return
        h = None
        for b in self.beads:
            if b.active and not b.moving and b.y > 0.95:
                h = b
                break
        if h is None:
            if len(self.beads) >= MAX:
                return
            h = Bead(0.985, 0.0)
            self.beads.append(h)
        h.age *= h.m / (h.m + m)
        h.m += m
        self.reservoir -= m

    def merge_pass(self):
        grip = self.k["grip"]
        bs = self.beads
        for i in range(len(bs)):
            bi = bs[i]
            if not bi.active:
                continue
            for j in range(i + 1, len(bs)):
                bj = bs[j]
                if not bj.active:
                    continue
                reach = (self.radius(bi.m) + self.radius(bj.m)) * 0.9
                if abs(bi.y - bj.y) > reach:
                    continue
                mi, mj = bi.m, bj.m
                mt = mi + mj
                if mt <= 0.0:
                    bj.active = False
                    continue
                was_moving = bi.moving or bj.moving
                now_moving = mt >= grip or (was_moving and mt >= grip * 0.4)
                vi = bi.v if bi.moving else 0.0
                vj = bj.v if bj.moving else 0.0
                bi.y = (mi * bi.y + mj * bj.y) / mt
                bi.age = (mi * bi.age + mj * bj.age) / mt
                bi.v = (mi * vi + mj * vj) / mt if now_moving else 0.0
                bi.m = mt
                bi.moving = now_moving
                bj.active = False
                self.emit(MERGE, mt)

    def nucleate(self):
        span = max(2, round(BEAD_SPACING * N))
        start = self.rng.randrange(span)
        f = self.film
        c0 = start
        while c0 + span <= N:
            seg = f[c0:c0 + span]
            s = sum(seg)
            if s >= NUCLEATE_MASS:
                ws = sum(seg[q] * (c0 + q + 0.5) for q in range(span))
                yc = (ws / s) / N
                if yc <= 0.94 and not any(b.active and abs(b.y - yc) < BEAD_SPACING * 0.6 for b in self.beads):
                    if len(self.beads) >= MAX:
                        return
                    for q in range(span):
                        f[c0 + q] *= 0.1
                    self.beads.append(Bead(yc, s * 0.9))
            c0 += span

    def freeze(self, b):
        r = self.radius(b.m)
        self.deposit(self.scab, b.y - r, b.y + r, b.m)
        self.emit(SCAB, b.m)
        b.active = False

    def land(self, b):
        self.pool += b.m
        self.emit(LAND, b.m)
        b.active = False

    # ---- the story's signature, read off the event log
    def signature(self, window=20.0):
        now = self.t
        ev = [e for e in self.events if e[0] >= now - window]
        counts = [0, 0, 0, 0]
        drip_t = []
        for t, kind, _ in ev:
            counts[kind] += 1
            if kind == DRIP:
                drip_t.append(t)
        span = min(window, max(now, 1e-3))
        if len(drip_t) >= 3:
            iv = [b - a for a, b in zip(drip_t, drip_t[1:])]
            mean = statistics.fmean(iv)
            cv = statistics.pstdev(iv) / mean if mean > 0 else 0.0
            bpm = 60.0 / mean
            feel = "metronome" if cv < 0.12 else ("swung" if cv < 0.4 else "rain")
        else:
            bpm, feel = 0.0, "waiting"
        mpd = counts[MERGE] / counts[DRIP] if counts[DRIP] else 0.0
        return counts, span, bpm, feel, mpd


# ------------------------------------------------------------------ rendering (lofi, after the shader)
STEPS = 72          # _PixelSteps
BAND_W = 4          # px per horizontal band
HALF_BANDS = 3      # track is 7 bands wide
BEAD_HEIGHT = 2.0   # _BeadHeight

W, H = 1200, 800
COL_W = W // 3
THREAD_TOP, THREAD_H = 112, 468
TAPE_TOP = THREAD_TOP + THREAD_H + 14
KNOB_TOP = TAPE_TOP + 4 * 11 + 40


def lerp3(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def dither(row, band, salt=0):
    h = math.sin((row * 127.1 + band * 311.7 + salt * 74.7)) * 43758.5453
    return h - math.floor(h)


def draw_thread(surf, sim, cx):
    pal = PRESETS[sim.story]
    rowh = THREAD_H / STEPS
    cell_h = 1.0 / STEPS
    half_span_unit = cell_h * BEAD_HEIGHT * 0.5

    def band_rect(row, band_idx):
        x = cx + band_idx * BAND_W - BAND_W // 2
        y = THREAD_TOP + (STEPS - 1 - row) * rowh
        return pygame.Rect(x, int(y), BAND_W, int(math.ceil(rowh)))

    # track
    for row in range(STEPS):
        r = pygame.Rect(cx - (HALF_BANDS * BAND_W) - BAND_W // 2, int(THREAD_TOP + (STEPS - 1 - row) * rowh),
                        (2 * HALF_BANDS + 1) * BAND_W, int(math.ceil(rowh)))
        pygame.draw.rect(surf, pal["track"], r)

    # film + scab (dithered, like the transparent shader)
    for row in range(STEPS):
        qy = (row + 0.5) / STEPS
        c = cell(qy)
        film_d, scab_d = sim.film[c] * N, sim.scab[c] * N
        film_amt = min(1.0, film_d * 0.8)
        scab_amt = min(1.0, scab_d * 1.2)
        for bi in range(-HALF_BANDS, HALF_BANDS + 1):
            a = abs(bi)
            n = dither(row, bi)
            if film_amt > 0.08 and a <= 1:
                alpha = min(1.0, film_amt * 1.5) * 0.65
                if n < alpha:
                    pygame.draw.rect(surf, lerp3(pal["track"], pal["fluid"], 0.32), band_rect(row, bi))
            if scab_amt > 0.05 and a <= 2:
                alpha = min(1.0, scab_amt * 1.8) * 0.85
                if n < alpha * 1.3:
                    col = lerp3(pal["scab"], (255, 255, 255), 0.0)
                    shade = 0.8 + 0.3 * n
                    col = tuple(min(255, int(ch * shade)) for ch in col)
                    pygame.draw.rect(surf, col, band_rect(row, bi))

    # pool
    pool_norm = max(0.0, min(1.0, sim.pool / max(sim.total, 1e-3) * 4.0))
    pool_rows = math.floor(pool_norm * STEPS * 0.22)
    for row in range(pool_rows):
        for bi in range(-HALF_BANDS, HALF_BANDS + 1):
            pygame.draw.rect(surf, pal["pool"], band_rect(row, bi))

    # beads
    for b in sim.beads:
        if not b.active:
            continue
        r_blocks = max(1.0, math.ceil((sim.radius(b.m) * 2.2) / cell_h))
        span = half_span_unit * min(r_blocks, 3.5)
        stiff = 1.0 + sim.k["coagulation"] * b.age * 1.5
        freeze = max(0.0, min(1.0, (stiff - 1.0) / (FREEZE_STIFF - 1.0)))
        col = lerp3(pal["fluid"], pal["scab"], freeze * 0.6)
        if not b.moving:  # pinned beads read slightly darker
            col = tuple(int(ch * 0.82) for ch in col)
        for row in range(STEPS):
            qy = (row + 0.5) / STEPS
            if abs(qy - b.y) <= span:
                for bi in range(-HALF_BANDS, HALF_BANDS + 1):
                    pygame.draw.rect(surf, col, band_rect(row, bi))

    # reservoir gauge above the thread
    gw = (2 * HALF_BANDS + 1) * BAND_W * 3
    frac = max(0.0, min(1.0, sim.reservoir / sim.total))
    gx = cx - gw // 2
    pygame.draw.rect(surf, pal["track"], (gx, THREAD_TOP - 12, gw, 4))
    pygame.draw.rect(surf, pal["fluid"], (gx, THREAD_TOP - 12, int(gw * frac), 4))


def draw_tape(surf, sim, x0, w, font):
    pal = PRESETS[sim.story]
    window = 20.0
    lane_cols = [pal["fluid"], (240, 240, 240), (255, 170, 60), (110, 160, 255)]
    for li, name in enumerate(LANES):
        y = TAPE_TOP + li * 11
        pygame.draw.rect(surf, pal["track"], (x0 + 44, y + 4, w - 44, 1))
        surf.blit(font.render(name, True, lane_cols[li]), (x0, y - 1))
    for t, kind, mass in sim.events:
        age = sim.t - t
        if age > window:
            continue
        x = x0 + 44 + int((1.0 - age / window) * (w - 46))
        y = TAPE_TOP + kind * 11
        h = 3 + min(6, int(mass * 2.5))
        pygame.draw.rect(surf, lane_cols[kind], (x, y + 5 - h // 2, 2, h))


def draw_labels(surf, sim, x0, w, selected, knob_idx, fonts):
    big, mid, small = fonts
    pal = PRESETS[sim.story]
    cx = x0 + w // 2
    title = big.render(pal["title"], True, pal["fluid"])
    surf.blit(title, (cx - title.get_width() // 2, 14))
    motif = small.render(pal["motif"], True, (160, 160, 160))
    surf.blit(motif, (cx - motif.get_width() // 2, 40))

    counts, span, bpm, feel, mpd = sim.signature()
    sig = ("%d bpm  |  %s  |  %.1f merges/drip" % (round(bpm), feel, mpd)) if bpm > 0 else feel
    s = mid.render(sig, True, (225, 225, 225))
    surf.blit(s, (cx - s.get_width() // 2, 62))
    ratio = "20s:  drip %d   merge %d   scab %d   land %d" % tuple(counts)
    r = small.render(ratio, True, (130, 130, 130))
    surf.blit(r, (cx - r.get_width() // 2, 84))

    # mass accounting line under the thread
    res, bm, fm, sm, pl = sim.mass_totals()
    acct = "tank %.1f  beads %.1f  film %.2f  scab %.1f  pool %.1f" % (res, bm, fm, sm, pl)
    a = small.render(acct, True, (110, 110, 110))
    surf.blit(a, (cx - a.get_width() // 2, THREAD_TOP + THREAD_H + 2))

    # knobs
    for i, name in enumerate(KNOBS):
        y = KNOB_TOP + i * 15
        is_sel = selected and i == knob_idx
        col = pal["fluid"] if is_sel else (120, 120, 120)
        lo, hi = RANGES[name]
        v = sim.k[name]
        frac = (v - lo) / (hi - lo)
        label = ("> " if is_sel else "  ") + "%-11s %5.2f" % (name, v)
        surf.blit(small.render(label, True, col), (x0 + 36, y))
        pygame.draw.rect(surf, pal["track"], (x0 + 200, y + 5, 100, 4))
        pygame.draw.rect(surf, col, (x0 + 200, y + 5, int(100 * max(0.0, min(1.0, frac))), 4))

    if selected:
        pygame.draw.rect(surf, pal["fluid"], (x0 + 6, 6, w - 12, H - 12), 1)


def main():
    headless = "--frames" in sys.argv
    frames = None
    shot = None
    if headless:
        os.environ.setdefault("SDL_VIDEODRIVER", "dummy")
        frames = int(sys.argv[sys.argv.index("--frames") + 1])
    if "--shot" in sys.argv:
        shot = sys.argv[sys.argv.index("--shot") + 1]

    pygame.init()
    screen = pygame.display.set_mode((W, H))
    pygame.display.set_caption("Drip Stories")
    pygame.key.set_repeat(250, 40)
    mono = pygame.font.match_font("couriernew,dejavusansmono,menlo,consolas,monospace")
    fonts = (pygame.font.Font(mono, 17), pygame.font.Font(mono, 14), pygame.font.Font(mono, 12))
    tape_font = fonts[2]

    sims = [Sim("squid", seed=1), Sim("web", seed=2), Sim("salt", seed=3)]
    sel, knob_idx, paused = 0, 0, False
    clock = pygame.time.Clock()
    frame = 0
    running = True

    while running:
        if headless:
            frame_dt = 1.0 / 60.0
        else:
            frame_dt = min(clock.tick(60) / 1000.0, 0.05)

        for ev in pygame.event.get():
            if ev.type == pygame.QUIT:
                running = False
            elif ev.type == pygame.KEYDOWN:
                k = ev.key
                if k == pygame.K_ESCAPE:
                    running = False
                elif k in (pygame.K_1, pygame.K_2, pygame.K_3):
                    sel = k - pygame.K_1
                elif k == pygame.K_TAB:
                    sel = (sel + 1) % 3
                elif k == pygame.K_SPACE:
                    paused = not paused
                elif k == pygame.K_UP:
                    knob_idx = (knob_idx - 1) % len(KNOBS)
                elif k == pygame.K_DOWN:
                    knob_idx = (knob_idx + 1) % len(KNOBS)
                elif k in (pygame.K_LEFT, pygame.K_RIGHT):
                    name = KNOBS[knob_idx]
                    lo, hi = RANGES[name]
                    d = (hi - lo) / 50.0 * (1 if k == pygame.K_RIGHT else -1)
                    sims[sel].k[name] = max(lo, min(hi, sims[sel].k[name] + d))
                elif k == pygame.K_s:
                    s = sims[sel]
                    s.set_story(STORY_ORDER[(STORY_ORDER.index(s.story) + 1) % len(STORY_ORDER)])
                elif k == pygame.K_r:
                    sims[sel].reset()
                elif k == pygame.K_a:
                    for s in sims:
                        s.reset()

        if not paused:
            steps = max(1, min(8, math.ceil(frame_dt / 0.008)))
            dt = frame_dt / steps
            for s in sims:
                for _ in range(steps):
                    s.step(dt)

        screen.fill((0, 0, 0))
        for i, s in enumerate(sims):
            x0 = i * COL_W
            pygame.draw.rect(screen, PRESETS[s.story]["bg"], (x0, 0, COL_W, H))
            draw_thread(screen, s, x0 + COL_W // 2)
            draw_tape(screen, s, x0 + 20, COL_W - 40, tape_font)
            draw_labels(screen, s, x0, COL_W, i == sel, knob_idx, fonts)
        if paused:
            screen.blit(fonts[1].render("PAUSED", True, (255, 255, 255)), (W // 2 - 30, H - 24))
        pygame.display.flip()

        frame += 1
        if frames is not None and frame >= frames:
            if shot:
                pygame.image.save(screen, shot)
            for s in sims:
                res, bm, fm, sm, pl = s.mass_totals()
                tot = res + bm + fm + sm + pl
                c, span, bpm, feel, mpd = s.signature()
                print("%-6s total=%.4f (start %.1f) events20s=%s bpm=%.0f feel=%s merges/drip=%.2f"
                      % (s.story, tot, s.total, c, bpm, feel, mpd))
            running = False

    pygame.quit()


if __name__ == "__main__":
    main()
