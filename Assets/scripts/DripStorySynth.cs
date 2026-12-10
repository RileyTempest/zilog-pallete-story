using System;
using UnityEngine;

[RequireComponent(typeof(Renderer))]
public class DripStorySynth : MonoBehaviour
{
    public enum StoryPreset
    {
        SquidInkQuillDropper,
        DewySpiderWebBlood,
        AlkalineNoodleBrine,
        SaltPanEvaporation
    }

    [Header("Story Selection")]
    public StoryPreset story = StoryPreset.SquidInkQuillDropper;
    public bool applyPresetInEditor = true;

    [Header("Minimal Synth Knobs")]
    [Range(0.1f, 5f)]   public float viscosity   = 0.8f;
    [Range(0f, 1f)]     public float coagulation = 0.1f;
    [Range(0.05f, 5f)]  public float delta       = 0.45f;
    [Range(0f, 1f)]     public float deltaJitter = 0.2f;
    [Range(0.3f, 6f)]   public float grip        = 1.2f;
    [Range(0f, 1f)]     public float shedding    = 0.25f;
    [Range(0.1f, 4f)]   public float hill        = 1.1f;

    [Header("Conservation & Loop")]
    public float totalFluid  = 60f;
    public float pulseMass   = 0.5f;
    public bool  recycle     = true;
    public float recycleRate = 0.6f;

    [Header("Lofi Output")]
    public bool showMinimalHud = true;

    // Flavor / poetry / background layer event hooks: (mass, y)
    public event Action<float, float> OnDrip;
    public event Action<float, float> OnMerge;
    public event Action<float, float> OnScab;
    public event Action<float, float> OnLand;
    public event Action<StoryPreset> OnStoryChanged;

    const int N   = 256;
    const int MAX = 96;

    const float beadRadius      = 0.012f;
    const float absorbRadius    = 0.04f;
    const float absorbRate      = 2.0f;
    const float nucleateMass    = 0.04f;
    const float beadSpacing     = 0.06f;
    const float lubrication     = 0.8f;
    const float scabDrag        = 1.5f;
    const float freezeStiffness = 6f;

    struct Bead
    {
        public float y, m, v, age;
        public bool moving, active;
    }

    Bead[] beads = new Bead[MAX];
    float[] film = new float[N];
    float[] scab = new float[N];
    float reservoir, pool;

    Color[] field = new Color[N];
    Vector4[] beadVecs = new Vector4[MAX];
    Texture2D fieldTex;
    Material mat;
    StoryPreset lastStory;
    float pulseTimer, nucleateTimer;

    static readonly int ID_Beads  = Shader.PropertyToID("_Beads");
    static readonly int ID_Count  = Shader.PropertyToID("_BeadCount");
    static readonly int ID_Pool   = Shader.PropertyToID("_Pool");
    static readonly int ID_Aspect = Shader.PropertyToID("_Aspect");
    static readonly int ID_Field  = Shader.PropertyToID("_FieldTex");

    void OnValidate()
    {
        if (!applyPresetInEditor) return;
        if (story != lastStory)
        {
            ApplyStoryPreset(story);
        }
    }

    void Start()
    {
        mat = GetComponent<Renderer>().material;
        var fmt = SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf)
            ? TextureFormat.RGBAHalf
            : TextureFormat.RGBAFloat;

        fieldTex = new Texture2D(N, 1, fmt, false, true);
        fieldTex.wrapMode = TextureWrapMode.Clamp;
        fieldTex.filterMode = FilterMode.Point;
        mat.SetTexture(ID_Field, fieldTex);

        ApplyStoryPreset(story);
        ResetSim();
    }

    void OnDestroy()
    {
        if (fieldTex) Destroy(fieldTex);
    }

    public void SelectStory(StoryPreset nextStory, bool resetFluid = false)
    {
        story = nextStory;
        ApplyStoryPreset(story);
        if (resetFluid) ResetSim();
        OnStoryChanged?.Invoke(story);
    }

    public void ApplyStoryPreset(StoryPreset preset)
    {
        lastStory = preset;
        switch (preset)
        {
            case StoryPreset.SquidInkQuillDropper:
                viscosity   = 0.55f;
                coagulation = 0.05f;
                delta       = 0.35f;
                deltaJitter = 0.15f;
                grip        = 1.10f;
                shedding    = 0.15f;
                hill        = 1.45f;
                break;

            case StoryPreset.DewySpiderWebBlood:
                viscosity   = 1.65f;
                coagulation = 0.32f;
                delta       = 0.55f;
                deltaJitter = 0.35f;
                grip        = 1.60f;
                shedding    = 0.65f;
                hill        = 0.95f;
                break;

            case StoryPreset.AlkalineNoodleBrine:
                viscosity   = 2.60f;
                coagulation = 0.18f;
                delta       = 0.80f;
                deltaJitter = 0.20f;
                grip        = 2.10f;
                shedding    = 0.50f;
                hill        = 0.70f;
                break;

            case StoryPreset.SaltPanEvaporation:
                viscosity   = 1.20f;
                coagulation = 0.85f;
                delta       = 0.65f;
                deltaJitter = 0.55f;
                grip        = 1.40f;
                shedding    = 0.35f;
                hill        = 0.85f;
                break;
        }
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
        if (story != lastStory)
        {
            SelectStory(story, false);
        }

        float frameDt = Mathf.Min(Time.deltaTime, 0.05f);
        int steps = Mathf.Clamp(Mathf.CeilToInt(frameDt / 0.008f), 1, 8);
        float dt = frameDt / steps;
        for (int s = 0; s < steps; s++) Step(dt);
        Upload();
    }

    void Step(float dt)
    {
        pulseTimer -= dt;
        if (pulseTimer <= 0f)
        {
            Pulse();
            float j = 1f + UnityEngine.Random.Range(-deltaJitter, deltaJitter);
            pulseTimer = Mathf.Max(0.02f, delta * j);
        }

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

        if (recycle && pool > 0f)
        {
            float back = Mathf.Min(pool, recycleRate * dt);
            pool -= back;
            reservoir += back;
        }

        for (int i = 0; i < MAX; i++)
        {
            if (!beads[i].active) continue;
            UpdateBead(i, dt);
        }

        MergePass();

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
            beads[i].m = m;
            beads[i].y = y;
            Freeze(i);
            return;
        }

        if (moving && m < grip * 0.4f)
        {
            moving = false;
            v = 0f;
        }
        else if (!moving && m >= grip)
        {
            moving = true;
            OnDrip?.Invoke(m, y);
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

            float got = Absorb(y - 2f * r, y - 0.3f * r, 1f - Mathf.Exp(-dt * 12f));
            if (got > 0f)
            {
                age *= m / (m + got);
                m += got;
            }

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
            float got = Absorb(y - absorbRadius, y + absorbRadius, 1f - Mathf.Exp(-absorbRate * dt));
            if (got > 0f)
            {
                age *= m / (m + got);
                m += got;
            }
        }

        beads[i].y = y;
        beads[i].m = m;
        beads[i].v = v;
        beads[i].age = age;
        beads[i].moving = moving;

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
            for (int k = 0; k < span; k++)
            {
                sum += film[c0 + k];
                wsum += film[c0 + k] * (c0 + k + 0.5f);
            }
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
            beadVecs[n++] = new Vector4(beads[i].y, Radius(beads[i].m), 0f, 0f);
        }
        for (int i = n; i < MAX; i++) beadVecs[i] = Vector4.zero;

        Vector3 s = transform.lossyScale;
        mat.SetFloat(ID_Aspect, Mathf.Abs(s.y) > 1e-5f ? Mathf.Abs(s.x / s.y) : 1f);
        mat.SetFloat(ID_Pool, Mathf.Clamp01(pool / Mathf.Max(totalFluid, 1e-3f) * 4f));
        mat.SetInt(ID_Count, n);
        mat.SetVectorArray(ID_Beads, beadVecs);
    }

    void OnGUI()
    {
        if (!showMinimalHud) return;

        GUILayout.BeginArea(new Rect(10, 10, 210, 175), GUI.skin.box);
        GUILayout.Label("Story: " + story);

        foreach (StoryPreset p in Enum.GetValues(typeof(StoryPreset)))
        {
            if (GUILayout.Button(p.ToString()))
            {
                SelectStory(p, false);
            }
        }

        if (GUILayout.Button("Reset"))
        {
            ResetSim();
        }
        GUILayout.EndArea();
    }
}