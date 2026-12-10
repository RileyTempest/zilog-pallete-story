using System;
using UnityEngine;

/// <summary>
/// Liquid on a thread. Total fluid is CONSERVED and lives in exactly five places:
///   reservoir -> beads (hanging / pinned / sliding) -> film (slime trail) -> scab (frozen) -> pool (floor)
/// The "story" is mass moving between those states. Nothing bounces; beads stick, grow, release, and eat each other.
///
/// Core knobs: viscosity, coagulation, delta (+jitter).
/// Supporting: grip, shedding, hill.
/// Attach to a tall Quad that uses Custom/zilog/DripThread1D.
/// </summary>
[RequireComponent(typeof(Renderer))]
public class DripThreadSynth : MonoBehaviour
{
    [Header("Core Knobs")]
    [Range(0.1f, 5f)]  public float viscosity   = 1.0f;   // slow + generous trail (honey) <-> fast + stingy (ink)
    [Range(0f, 1f)]    public float coagulation = 0.15f;  // how fast fluid stiffens with age; extreme = scabs
    [Range(0.05f, 5f)] public float delta       = 0.5f;   // seconds between factory pulses
    [Range(0f, 1f)]    public float deltaJitter = 0.3f;   // 0 metronome .. 1 rain / heartbeat

    [Header("Supporting Knobs")]
    [Range(0.3f, 6f)]  public float grip     = 1.5f;      // mass a bead needs before it breaks loose
    [Range(0f, 1f)]    public float shedding = 0.35f;     // fraction of mass left behind as trail (aquafabwa dial)
    [Range(0.1f, 4f)]  public float hill     = 1.0f;      // gravity / slope

    [Header("Conservation")]
    public float totalFluid  = 60f;
    public float pulseMass   = 0.5f;    // mass the factory adds per pulse
    public bool  recycle     = true;    // pool drains back to the reservoir, so the factory drips again
    public float recycleRate = 0.6f;    // mass per second

    [Header("Thread Fine Tuning")]
    public float beadRadius     = 0.012f; // radius of a mass-1 bead (in height units)
    public float absorbRadius   = 0.04f;  // how far a pinned bead drinks film from
    public float absorbRate     = 2.0f;
    public float nucleateMass   = 0.04f;  // film in one window needed to bead up (Plateau-Rayleigh-ish)
    public float beadSpacing    = 0.06f;  // spacing of the film's beading
    public float lubrication    = 0.8f;   // wet thread = faster
    public float scabDrag       = 1.5f;   // scabbed thread = slower
    public float freezeStiffness = 6f;    // bead turns to scab when stiffness reaches this

    [Header("Debug")]
    public bool showHud = true;

    // Hooks for audio / other systems: (mass, y)
    public event Action<float, float> OnDrip;   // hanging bead let go
    public event Action<float, float> OnMerge;  // two beads coalesced
    public event Action<float, float> OnScab;   // a bead froze onto the thread
    public event Action<float, float> OnLand;   // a bead hit the pool

    const int N   = 256;  // thread cells
    const int MAX = 96;   // max beads

    struct Bead
    {
        public float y, m, v, age;
        public bool moving, active;
    }

    Bead[] beads = new Bead[MAX];
    float[] film = new float[N];   // mass per cell
    float[] scab = new float[N];   // mass per cell
    float reservoir, pool;

    Color[] field = new Color[N];
    Vector4[] beadVecs = new Vector4[MAX];
    Texture2D fieldTex;
    Material mat;
    float pulseTimer, nucleateTimer;

    static readonly int ID_Beads = Shader.PropertyToID("_Beads");
    static readonly int ID_Count = Shader.PropertyToID("_BeadCount");
    static readonly int ID_Pool = Shader.PropertyToID("_Pool");
    static readonly int ID_Aspect = Shader.PropertyToID("_Aspect");
    static readonly int ID_Field = Shader.PropertyToID("_FieldTex");

    void Start()
    {
        mat = GetComponent<Renderer>().material;
        var fmt = SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf) ? TextureFormat.RGBAHalf : TextureFormat.RGBAFloat;
        fieldTex = new Texture2D(N, 1, fmt, false, true);
        fieldTex.wrapMode = TextureWrapMode.Clamp;
        fieldTex.filterMode = FilterMode.Bilinear;
        mat.SetTexture(ID_Field, fieldTex);
        ResetSim();
    }

    void OnDestroy()
    {
        if (fieldTex) Destroy(fieldTex);
        if (mat) Destroy(mat);
    }

    [ContextMenu("Reset Fluid")]
    public void ResetSim()
    {
        Array.Clear(beads, 0, MAX);
        Array.Clear(film, 0, N);
        Array.Clear(scab, 0, N);
        reservoir = totalFluid;
        pool = 0f;
        pulseTimer = 0f;
        nucleateTimer = 0f;
    }

    void Update()
    {
        float frameDt = Mathf.Min(Time.deltaTime, 0.05f);
        int steps = Mathf.Clamp(Mathf.CeilToInt(frameDt / 0.008f), 1, 8);
        float dt = frameDt / steps;
        for (int s = 0; s < steps; s++) Step(dt);
        Upload();
    }

    // ---------------------------------------------------------------- simulation

    void Step(float dt)
    {
        // 1. Factory: delta + jitter
        pulseTimer -= dt;
        if (pulseTimer <= 0f)
        {
            Pulse();
            float j = 1f + UnityEngine.Random.Range(-deltaJitter, deltaJitter);
            pulseTimer = Mathf.Max(0.02f, delta * j);
        }

        // 2. Film slowly hardens into scab (coagulation)
        float hard = 1f - Mathf.Exp(-coagulation * 0.4f * dt);
        if (hard > 0f)
        {
            for (int c = 0; c < N; c++)
            {
                float h = film[c] * hard;
                film[c] -= h;
                scab[c] += h;
            }
        }

        // 3. Recycle: pool returns to the reservoir
        if (recycle && pool > 0f)
        {
            float back = Mathf.Min(pool, recycleRate * dt);
            pool -= back;
            reservoir += back;
        }

        // 4. Beads
        for (int i = 0; i < MAX; i++)
        {
            if (!beads[i].active) continue;
            UpdateBead(i, dt);
        }

        // 5. Merges
        MergePass();

        // 6. Film beads up into little droplets (the covalent-bond minis)
        nucleateTimer -= dt;
        if (nucleateTimer <= 0f)
        {
            nucleateTimer = 0.12f;
            Nucleate();
        }
    }

    void UpdateBead(int i, float dt)
    {
        float y = beads[i].y, m = beads[i].m, v = beads[i].v, age = beads[i].age;
        bool moving = beads[i].moving;

        age += dt;
        float stiff = 1f + coagulation * age * 1.5f;
        if (stiff >= freezeStiffness)
        {
            beads[i].m = m; beads[i].y = y;
            Freeze(i);
            return;
        }

        // Hysteresis: needs `grip` to release, lets go of the thread's hold below 40% of it
        if (moving && m < grip * 0.4f) { moving = false; v = 0f; }
        else if (!moving && m >= grip)
        {
            moving = true;
            if (y > 0.95f) OnDrip?.Invoke(m, y);
        }

        float r = Radius(m);

        if (moving)
        {
            int c = Cell(y);
            float wet = Mathf.Min(lubrication * PeekDensity(y - 2f * r, y), 3f);
            float drag = 1f + scabDrag * Mathf.Min(scab[c] * N, 20f);
            float target = hill * 0.6f * Cbrt(m) * (1f + wet) / (viscosity * stiff * drag);
            v += (target - v) * (1f - Mathf.Exp(-dt * 6f));

            float oldY = y;
            y -= v * dt;

            // Sweep up film ahead (big fish eat small fish)
            float got = Absorb(y - 2f * r, y - 0.3f * r, 1f - Mathf.Exp(-dt * 12f));
            if (got > 0f) { age *= m / (m + got); m += got; }

            // Shed trail behind
            float k = shedding * 2.5f * viscosity / (1f + viscosity);
            float dm = m * (1f - Mathf.Exp(-k * (oldY - y)));
            if (dm > 0f)
            {
                m -= dm;
                Deposit(film, y + 0.3f * r, y + 1.5f * r, dm);
            }
        }
        else
        {
            // Pinned beads drink nearby film and grow
            float got = Absorb(y - absorbRadius, y + absorbRadius, 1f - Mathf.Exp(-absorbRate * dt));
            if (got > 0f) { age *= m / (m + got); m += got; }
        }

        beads[i].y = y; beads[i].m = m; beads[i].v = v; beads[i].age = age; beads[i].moving = moving;

        if (y <= 0f) Land(i);
    }

    void Pulse()
    {
        float m = Mathf.Min(pulseMass, reservoir);
        if (m <= 1e-5f) return;

        int h = FindHanging();
        if (h < 0)
        {
            h = Alloc();
            if (h < 0) return;
            beads[h] = new Bead { y = 0.985f, m = 0f, v = 0f, age = 0f, moving = false, active = true };
        }
        // fresh fluid dilutes the bead's age
        beads[h].age *= beads[h].m / (beads[h].m + m);
        beads[h].m += m;
        reservoir -= m;
    }

    void MergePass()
    {
        for (int i = 0; i < MAX; i++)
        {
            if (!beads[i].active) continue;
            for (int j = i + 1; j < MAX; j++)
            {
                if (!beads[j].active) continue;
                float reach = (Radius(beads[i].m) + Radius(beads[j].m)) * 0.9f;
                if (Mathf.Abs(beads[i].y - beads[j].y) > reach) continue;

                float mi = beads[i].m, mj = beads[j].m, mt = mi + mj;
                if (mt <= 0f) { beads[j].active = false; continue; }
                bool wasMoving = beads[i].moving || beads[j].moving;
                bool nowMoving = mt >= grip || (wasMoving && mt >= grip * 0.4f);

                // momentum is conserved; a pinned partner has v=0, so it grabs and slows the big bead ("bloop")
                float vi = beads[i].moving ? beads[i].v : 0f;
                float vj = beads[j].moving ? beads[j].v : 0f;

                beads[i].y = (mi * beads[i].y + mj * beads[j].y) / mt;
                beads[i].age = (mi * beads[i].age + mj * beads[j].age) / mt;
                beads[i].v = nowMoving ? (mi * vi + mj * vj) / mt : 0f;
                beads[i].m = mt;
                beads[i].moving = nowMoving;
                beads[j].active = false;
                OnMerge?.Invoke(mt, beads[i].y);
            }
        }
    }

    void Nucleate()
    {
        int span = Mathf.Max(2, Mathf.RoundToInt(beadSpacing * N));
        int start = UnityEngine.Random.Range(0, span);
        for (int c0 = start; c0 + span <= N; c0 += span)
        {
            float sum = 0f, wsum = 0f;
            for (int k = 0; k < span; k++) { sum += film[c0 + k]; wsum += film[c0 + k] * (c0 + k + 0.5f); }
            if (sum < nucleateMass) continue;

            float yc = (wsum / sum) / N;
            if (yc > 0.94f) continue;
            if (BeadNear(yc, beadSpacing * 0.6f)) continue;

            int idx = Alloc();
            if (idx < 0) return;

            for (int k = 0; k < span; k++) film[c0 + k] *= 0.1f;
            beads[idx] = new Bead { y = yc, m = sum * 0.9f, v = 0f, age = 0f, moving = false, active = true };
        }
    }

    void Freeze(int i)
    {
        float r = Radius(beads[i].m);
        Deposit(scab, beads[i].y - r, beads[i].y + r, beads[i].m);
        OnScab?.Invoke(beads[i].m, beads[i].y);
        beads[i].active = false;
    }

    void Land(int i)
    {
        pool += beads[i].m;
        OnLand?.Invoke(beads[i].m, 0f);
        beads[i].active = false;
    }

    // ---------------------------------------------------------------- helpers

    static float Cbrt(float x) { return Mathf.Pow(Mathf.Max(x, 0f), 1f / 3f); }
    float Radius(float m) { return Mathf.Max(0.003f, beadRadius * Cbrt(m)); }
    static int Cell(float y) { return Mathf.Clamp((int)(y * N), 0, N - 1); }

    int Alloc()
    {
        for (int i = 0; i < MAX; i++) if (!beads[i].active) return i;
        return -1;
    }

    int FindHanging()
    {
        for (int i = 0; i < MAX; i++)
            if (beads[i].active && !beads[i].moving && beads[i].y > 0.95f) return i;
        return -1;
    }

    bool BeadNear(float y, float dist)
    {
        for (int i = 0; i < MAX; i++)
            if (beads[i].active && Mathf.Abs(beads[i].y - y) < dist) return true;
        return false;
    }

    // Take `frac` of the film in [y0,y1]; returns mass taken
    float Absorb(float y0, float y1, float frac)
    {
        int c0 = Cell(Mathf.Min(y0, y1)), c1 = Cell(Mathf.Max(y0, y1));
        float sum = 0f;
        for (int c = c0; c <= c1; c++)
        {
            float t = film[c] * frac;
            film[c] -= t;
            sum += t;
        }
        return sum;
    }

    // Film density (mass per unit length) averaged over [y0,y1]
    float PeekDensity(float y0, float y1)
    {
        int c0 = Cell(Mathf.Min(y0, y1)), c1 = Cell(Mathf.Max(y0, y1));
        float sum = 0f;
        for (int c = c0; c <= c1; c++) sum += film[c];
        return sum / (c1 - c0 + 1) * N;
    }

    static void Deposit(float[] arr, float y0, float y1, float mass)
    {
        int c0 = Cell(Mathf.Min(y0, y1)), c1 = Cell(Mathf.Max(y0, y1));
        float each = mass / (c1 - c0 + 1);
        for (int c = c0; c <= c1; c++) arr[c] += each;
    }

    // ---------------------------------------------------------------- rendering

    void Upload()
    {
        if (mat == null) return;

        for (int c = 0; c < N; c++)
            field[c] = new Color(film[c] * N, scab[c] * N, 0f, 0f);
        fieldTex.SetPixels(field);
        fieldTex.Apply(false);

        int n = 0;
        for (int i = 0; i < MAX; i++)
        {
            if (!beads[i].active) continue;
            float stiff = 1f + coagulation * beads[i].age * 1.5f;
            float freeze = Mathf.Clamp01((stiff - 1f) / (freezeStiffness - 1f));
            beadVecs[n++] = new Vector4(beads[i].y, Radius(beads[i].m), freeze, beads[i].moving ? 2f : 1f);
        }
        for (int i = n; i < MAX; i++) beadVecs[i] = Vector4.zero;

        Vector3 s = transform.lossyScale;
        mat.SetFloat(ID_Aspect, Mathf.Abs(s.y) > 1e-5f ? Mathf.Abs(s.x / s.y) : 1f);
        mat.SetFloat(ID_Pool, Mathf.Clamp01(pool / Mathf.Max(totalFluid, 1e-3f) * 4f));
        mat.SetInt(ID_Count, n);
        mat.SetVectorArray(ID_Beads, beadVecs);
    }

    // ---------------------------------------------------------------- HUD: the story as mass accounting

    static float Sum(float[] a) { float s = 0f; for (int i = 0; i < a.Length; i++) s += a[i]; return s; }

    void OnGUI()
    {
        if (!showHud) return;

        float bm = 0f;
        for (int i = 0; i < MAX; i++) if (beads[i].active) bm += beads[i].m;
        float fm = Sum(film), sm = Sum(scab);
        float total = reservoir + bm + fm + sm + pool;

        GUILayout.BeginArea(new Rect(10, 10, 280, 420), GUI.skin.box);
        GUILayout.Label("DripThread  (conserved)  total " + total.ToString("F2"));
        Bar("reservoir", reservoir, total, new Color(0.5f, 0.5f, 0.6f));
        Bar("beads",     bm,        total, new Color(0.9f, 0.2f, 0.25f));
        Bar("film",      fm,        total, new Color(0.8f, 0.5f, 0.5f));
        Bar("scab",      sm,        total, new Color(0.35f, 0.15f, 0.12f));
        Bar("pool",      pool,      total, new Color(0.6f, 0.2f, 0.2f));

        GUILayout.Space(6);
        viscosity   = Knob("viscosity",   viscosity,   0.1f, 5f);
        coagulation = Knob("coagulation", coagulation, 0f, 1f);
        delta       = Knob("delta",       delta,       0.05f, 5f);
        deltaJitter = Knob("jitter",      deltaJitter, 0f, 1f);
        grip        = Knob("grip",        grip,        0.3f, 6f);
        shedding    = Knob("shedding",    shedding,    0f, 1f);
        hill        = Knob("hill",        hill,        0.1f, 4f);
        if (GUILayout.Button("Reset fluid")) ResetSim();
        GUILayout.EndArea();
    }

    static void Bar(string label, float v, float total, Color c)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, GUILayout.Width(70));
        Rect r = GUILayoutUtility.GetRect(150, 12);
        var old = GUI.color;
        GUI.color = new Color(0.15f, 0.15f, 0.15f);
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = c;
        r.width *= total > 1e-5f ? Mathf.Clamp01(v / total) : 0f;
        GUI.DrawTexture(r, Texture2D.whiteTexture);
        GUI.color = old;
        GUILayout.EndHorizontal();
    }

    static float Knob(string label, float v, float min, float max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, GUILayout.Width(80));
        v = GUILayout.HorizontalSlider(v, min, max);
        GUILayout.EndHorizontal();
        return v;
    }
}