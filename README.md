# `zilog` — Drip Thread Synth

> **Zilog is a minimalistic game idea.**  
> A Prototype. run drip stories in the python scripts to understand how to use the shader parameters. 
> Zilog is a collection of stories rendered in shader code.
> Eventually the player will need to identify the story by intuition. 
> Mass moves between conserved states—`reservoir`, `beads`, `film`, `scab`, and `pool`. All to aid in creating convincing 'actors' for a simple story. 
> The only thing to observe is the pixel-drips. Which style of action gives away the story?

---

## Visuals & Aesthetic

| Layer | Role | Notes |
| :--- | :--- | :--- |
| **Sculpted Stone Backdrop** | Carved eye, relief masonry, and cobalt vs. blood-rust contrast | Provides a calm central channel for high-contrast drip legibility[cite: 4, 6] |
| **Transparent Lofi Drip Shader** | Quantized crimson beads, trail dither, scab crust, and floor pool | Composites cleanly over the background without revealing internal debug colors |
| **Conserved 5-State Driver** | `DripStorySynth.cs` physics & mass accounting | Emits `OnDrip`, `OnMerge`, `OnScab`, `OnLand`, and `OnStoryChanged` hooks |

### Preview

<!-- Replace paths below with actual files committed to your repository -->
![Cobalt & Blood-Rust Carved Eye Backdrop](Assets/images/Gemini_Generated_Image_5s70005s70005s70.jpeg)

<details>
<summary><strong>Optional: Animated Capture &amp; Alternate Shader Studies</strong></summary>

* **Live Run Capture:** `![Drip Track Motion](docs/media/drip-capture.gif)`
* **Symmetrical Rorschach / Hatch Study:** `CobaltBloodRorschachBg.shader` (mirrored blot lobes, crosshatching, woodcut stipple, halftone grid, and calm-lane suppression)

</details>

---

## Story Presets (`StoryPreset`)

| Preset | Character | Motion &amp; Mass Bias |
| :--- | :--- | :--- |
| **SquidInkQuillDropper** | Snappy release, low crusting | Fast descent, low coagulation, clean cadence |
| **DewySpiderWebBlood** | Dew-lubricated flow &amp; bead merging | Elevated film shedding, moderate coagulation, coalescing drops |
| **AlkalineNoodleBrine** | Heavy drag &amp; slow accumulation | High viscosity, lower slope speed, steady pool build |
| **SaltPanEvaporation** | Brittle stiffening &amp; crusting | High coagulation, frequent scab transitions |

---

## Event Hooks for Poetry, Flavor &amp; Audio

`DripStorySynth` exposes C# events so a secondary layer (flavor text, lyric/poetry generator, or audio/MIDI triggers) can react to transitions without bloating the core loop[cite: 2]:

* `OnDrip(float mass, float y)` — a bead reaches `grip` and breaks free[cite: 2]
* `OnMerge(float totalMass, float y)` — beads coalesce along the thread[cite: 2]
* `OnScab(float mass, float y)` — aging fluid stiffens past `freezeStiffness` into scab[cite: 2]
* `OnLand(float mass, float y)` — a bead reaches the bottom pool (`y <= 0`)[cite: 2]
* `OnStoryChanged(StoryPreset preset)` — active story preset switches

---

## Project Layout

```text
lets-test-zilog-001/
├── Assets/
│   ├── ...                        # Shaders, C# synth driver, materials, and textures
├── Packages/
├── ProjectSettings/
└── README.md