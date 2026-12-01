using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Efeito puramente visual: milhares de particulas ambiente (vagalumes/poeira)
/// que acompanham a camera, com parallax por profundidade, vento e pulso de brilho.
///
/// A posicao e a cor de CADA particula sao calculadas em paralelo (Parallel.For)
/// sobre arrays de dados puros - nenhuma API da Unity dentro das threads. A thread
/// principal so captura tempo/camera antes e envia vertices/cores ao Mesh depois
/// (um unico draw call). Nao toca em nenhuma regra de jogo.
/// </summary>
[DisallowMultipleComponent]
public class AmbientParticles : MonoBehaviour
{
    [Header("Quantidade / paralelismo")]
    [Min(1)] public int count = 4000;
    public bool useParallel = true;
    [Tooltip("Particulas processadas por tarefa paralela.")]
    [Min(16)] public int batchSize = 256;

    [Header("Visual")]
    public Color colorNear = new Color(1f, 0.9f, 0.5f, 0.9f);
    public Color colorFar = new Color(0.6f, 0.8f, 1f, 0.45f);
    public Vector2 sizeRange = new Vector2(0.04f, 0.14f);
    public int sortingOrder = -5;

    [Header("Movimento")]
    public float wind = 1.2f;
    public float rise = 0.15f;
    [Tooltip("Quanto a dificuldade (0..1) acelera o vento.")]
    public float difficultyWindBoost = 2.5f;
    public float areaPadding = 2f;

    // dados por particula (somente leitura dentro das threads)
    private float[] _baseX, _baseY, _depth, _phase, _size, _freq;
    private Vector3[] _verts;
    private Color32[] _cols;
    private Mesh _mesh;
    private Camera _cam;
    private DifficultyDriver _difficulty;
    private float _windOffset;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void AutoCreate()
    {
        if (FindFirstObjectByType<AmbientParticles>() != null) return;
        new GameObject("AmbientParticles").AddComponent<AmbientParticles>();
    }

    void Start()
    {
        _cam = Camera.main;
        _difficulty = FindFirstObjectByType<DifficultyDriver>();
        BuildBuffers();
    }

    void BuildBuffers()
    {
        var rng = new System.Random(12345);
        _baseX = new float[count]; _baseY = new float[count];
        _depth = new float[count]; _phase = new float[count];
        _size = new float[count]; _freq = new float[count];
        _verts = new Vector3[count * 4];
        _cols = new Color32[count * 4];
        var tris = new int[count * 6];
        var uv = new Vector2[count * 4];

        for (int i = 0; i < count; i++)
        {
            _baseX[i] = (float)rng.NextDouble();
            _baseY[i] = (float)rng.NextDouble();
            _depth[i] = (float)rng.NextDouble();
            _phase[i] = (float)rng.NextDouble() * 6.2831853f;
            _freq[i] = 0.5f + (float)rng.NextDouble() * 1.5f;
            _size[i] = Mathf.Lerp(sizeRange.x, sizeRange.y, (float)rng.NextDouble());

            int v = i * 4, t = i * 6;
            tris[t] = v; tris[t + 1] = v + 1; tris[t + 2] = v + 2;
            tris[t + 3] = v; tris[t + 4] = v + 2; tris[t + 5] = v + 3;
        }

        _mesh = new Mesh { name = "AmbientParticlesMesh", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        _mesh.MarkDynamic();
        _mesh.vertices = _verts;
        _mesh.uv = uv;
        _mesh.triangles = tris;
        _mesh.colors32 = _cols;
        _mesh.bounds = new Bounds(Vector3.zero, new Vector3(1e5f, 1e5f, 1f));

        gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
        var mr = gameObject.AddComponent<MeshRenderer>();
        mr.sharedMaterial = new Material(Shader.Find("Sprites/Default"));
        mr.sortingOrder = sortingOrder;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;
    }

    void LateUpdate()
    {
        if (_mesh == null) return;
        if (_cam == null) { _cam = Camera.main; if (_cam == null) return; }

        // --- captura na thread principal (API da Unity) ---
        float t = Time.time;
        float dt = Time.deltaTime;
        float diff = _difficulty != null ? _difficulty.Difficulty : 0f;
        _windOffset += (wind + diff * difficultyWindBoost) * dt;
        float windOffset = _windOffset;

        Vector3 cp = _cam.transform.position;
        float halfH = _cam.orthographicSize + areaPadding;
        float halfW = _cam.orthographicSize * _cam.aspect + areaPadding;
        float w = halfW * 2f, h = halfH * 2f;
        float camX = cp.x, camY = cp.y;
        float riseSpeed = rise;
        Color near = colorNear, far = colorFar;

        // --- simulacao paralela (apenas dados puros) ---
        if (useParallel)
        {
            int batches = (count + batchSize - 1) / batchSize;
            Parallel.For(0, batches, b =>
            {
                int start = b * batchSize;
                int end = System.Math.Min(start + batchSize, count);
                Simulate(start, end, t, windOffset, camX, camY, w, h, riseSpeed, near, far);
            });
        }
        else
        {
            Simulate(0, count, t, windOffset, camX, camY, w, h, riseSpeed, near, far);
        }

        // --- envio ao Mesh na thread principal ---
        _mesh.vertices = _verts;
        _mesh.colors32 = _cols;
    }

    void Simulate(int start, int end, float t, float windOffset, float camX, float camY,
                  float w, float h, float riseSpeed, Color near, Color far)
    {
        for (int i = start; i < end; i++)
        {
            float d = _depth[i];                 // 0 = longe, 1 = perto
            float speed = 0.3f + d * 0.7f;       // parallax: perto move mais

            // posicao dentro da area visivel (wrap), com parallax em relacao a camera
            float lx = Mod(_baseX[i] * w - camX * (1f - speed) * 0.5f - windOffset * speed, w);
            float ly = Mod(_baseY[i] * h + t * riseSpeed * speed, h);
            float x = camX - w * 0.5f + lx;
            float y = camY - h * 0.5f + ly + Mathf.Sin(t * _freq[i] + _phase[i]) * 0.25f * speed;

            // pulso de brilho
            float pulse = 0.5f + 0.5f * Mathf.Sin(t * _freq[i] * 2f + _phase[i]);
            float a = Mathf.Lerp(far.a, near.a, d) * (0.35f + 0.65f * pulse);
            float r = Mathf.Lerp(far.r, near.r, d);
            float g = Mathf.Lerp(far.g, near.g, d);
            float bl = Mathf.Lerp(far.b, near.b, d);
            var c = new Color32(
                (byte)(Mathf.Clamp01(r) * 255f), (byte)(Mathf.Clamp01(g) * 255f),
                (byte)(Mathf.Clamp01(bl) * 255f), (byte)(Mathf.Clamp01(a) * 255f));

            float s = _size[i] * (0.6f + 0.8f * d) * (0.8f + 0.4f * pulse);
            int v = i * 4;
            _verts[v]     = new Vector3(x - s, y - s, 0f);
            _verts[v + 1] = new Vector3(x - s, y + s, 0f);
            _verts[v + 2] = new Vector3(x + s, y + s, 0f);
            _verts[v + 3] = new Vector3(x + s, y - s, 0f);
            _cols[v] = _cols[v + 1] = _cols[v + 2] = _cols[v + 3] = c;
        }
    }

    static float Mod(float a, float m)
    {
        float r = a % m;
        return r < 0f ? r + m : r;
    }

    void OnDestroy()
    {
        if (_mesh != null) Destroy(_mesh);
    }
}
