using UnityEngine;

public class DripTrackSynth : MonoBehaviour
{
    [Header("The 5 Modular Knobs")]
    [Range(0.1f, 15f)] public float factoryCadence = 2.5f;   // Spawns per second
    [Range(0.1f, 5f)]  public float gravity = 1.8f;          // Downward pull
    [Range(0.1f, 1.2f)] public float pingPongBounce = 0.85f; // Floor & collision restitution
    [Range(0.5f, 10f)] public float timeOfLife = 4.0f;       // Base TTL in seconds
    [Range(0f, 1f)]    public float ttlGranularity = 0.4f;   // Randomness variance (0..1)

    [Header("1D Track Tuning")]
    [Range(0f, 2f)]    public float airDrag = 0.25f;
    public float dropSize = 0.025f;

    private const int MAX_DROPS = 32;
    private struct Drop
    {
        public float y;
        public float vy;
        public float life;
        public float maxLife;
        public bool active;
    }

    private Drop[] drops = new Drop[MAX_DROPS];
    private Vector4[] shaderDrops = new Vector4[MAX_DROPS];
    private Material mat;
    private float spawnTimer = 0f;

    void Start()
    {
        mat = GetComponent<Renderer>().material;
    }

    void Update()
    {
        float dt = Time.deltaTime;

        // 1. Factory Cadence (Spawn at top: y = 1.0)
        spawnTimer += dt * factoryCadence;
        if (spawnTimer >= 1f)
        {
            spawnTimer -= 1f;
            SpawnDrop();
        }

        // 2. Integrate Physics & TTL
        for (int i = 0; i < MAX_DROPS; i++)
        {
            if (!drops[i].active) continue;

            // Gravity & simple air resistance
            drops[i].vy -= gravity * dt;
            drops[i].vy *= Mathf.Clamp01(1f - airDrag * dt);
            drops[i].y += drops[i].vy * dt;

            // Gross Ping-Pong Floor Bounce (y = 0.0)
            if (drops[i].y <= 0f)
            {
                drops[i].y = 0f;
                drops[i].vy = Mathf.Abs(drops[i].vy) * pingPongBounce;
            }
            // Ceiling cap (y = 1.0)
            else if (drops[i].y >= 1f)
            {
                drops[i].y = 1f;
                drops[i].vy = -Mathf.Abs(drops[i].vy) * pingPongBounce;
            }

            // Lifetime tick
            drops[i].life -= dt;
            if (drops[i].life <= 0f)
                drops[i].active = false;
        }

        // 3. Drip-to-Drip 1D Collisions (Boink)
        for (int i = 0; i < MAX_DROPS; i++)
        {
            if (!drops[i].active) continue;
            for (int j = i + 1; j < MAX_DROPS; j++)
            {
                if (!drops[j].active) continue;

                float dist = drops[i].y - drops[j].y;
                if (Mathf.Abs(dist) < dropSize)
                {
                    // Separate them slightly so they don't stick
                    float overlap = (dropSize - Mathf.Abs(dist)) * 0.5f;
                    float dir = dist >= 0f ? 1f : -1f;
                    drops[i].y += dir * overlap;
                    drops[j].y -= dir * overlap;

                    // Swap & scale velocities for ping-pong boink
                    float vi = drops[i].vy;
                    float vj = drops[j].vy;
                    drops[i].vy = vj * pingPongBounce;
                    drops[j].vy = vi * pingPongBounce;
                }
            }
        }

        // 4. Push state to Shader
        for (int i = 0; i < MAX_DROPS; i++)
        {
            if (drops[i].active)
                shaderDrops[i] = new Vector4(drops[i].y, drops[i].life / drops[i].maxLife, 1f, 0f);
            else
                shaderDrops[i] = Vector4.zero;
        }

        mat.SetInt("_DropCount", MAX_DROPS);
        mat.SetVectorArray("_Drops", shaderDrops);
    }

    void SpawnDrop()
    {
        for (int i = 0; i < MAX_DROPS; i++)
        {
            if (!drops[i].active)
            {
                float variance = Random.Range(-ttlGranularity, ttlGranularity) * timeOfLife;
                float ttl = Mathf.Max(0.1f, timeOfLife + variance);

                drops[i] = new Drop
                {
                    y = 0.98f,
                    vy = 0f,
                    life = ttl,
                    maxLife = ttl,
                    active = true
                };
                break;
            }
        }
    }
}