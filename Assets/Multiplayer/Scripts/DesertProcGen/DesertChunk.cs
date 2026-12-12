using UnityEngine;
using UnityEngine.Rendering;

// ─────────────────────────────────────────────────────────────────────────
//  Plain data bag passed from DesertChunkManager into each DesertChunk.
//  All values here are already validated/clamped by the manager, but the
//  chunk itself re-guards the ones that matter for correctness (division,
//  Pow bases) since it has no way to know who else might construct one.
// ─────────────────────────────────────────────────────────────────────────
public class DesertChunkSettings
{
    public Vector2Int   coord;
    public int          chunkSize;
    public int          meshResolution;   // vertices per side of the chunk mesh

    public float         duneScale;        // world units per large-dune noise cycle
    public float         duneShapePower;   // exponent applied to dune noise (crest sharpening)
    public float         detailScale;      // world units per fine-ripple noise cycle
    public float         detailWeight;     // 0..1 blend weight of ripple vs. dune
    public float         amplitude;        // final world-space max height
    public float         textureTiling;    // world units per texture repeat

    public float         offsetX;          // world-seed noise offset (shared by all chunks)
    public float         offsetZ;

    public GameObject[]  rockPrefabs;
    public int           rocksPerChunk;
    public float         minRockScale;
    public float         maxRockScale;

    public Material       sandMaterial;
    public int             seed;
}

// ─────────────────────────────────────────────────────────────────────────
//  A single desert chunk, built as a plain procedural mesh (no Unity
//  Terrain). Height is a pure function of WORLD-space XZ, so:
//    - adjacent chunks sample the exact same value at a shared border
//      vertex -> no seams / no popping.
//    - normals are computed analytically from that same function via
//      finite differences -> lighting matches exactly across chunk
//      borders too (RecalculateNormals() can't do this, since it only
//      knows about triangles inside a single chunk's own mesh).
// ─────────────────────────────────────────────────────────────────────────
public class DesertChunk
{
    private GameObject          _root;
    private DesertChunkSettings _settings;
    private Vector3             _worldOrigin;

    private static bool _hasWarnedMissingMaterial;

    public DesertChunk(Vector2Int coord, DesertChunkSettings s)
    {
        _settings    = s;
        _worldOrigin = new Vector3(coord.x * s.chunkSize, 0f, coord.y * s.chunkSize);

        _root = new GameObject($"Chunk_{coord.x}_{coord.y}");
        _root.transform.position = _worldOrigin;

        Mesh mesh = BuildMesh(_worldOrigin, s);

        MeshFilter filter = _root.AddComponent<MeshFilter>();
        filter.sharedMesh = mesh;

        MeshRenderer renderer = _root.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = ResolveMaterial(s);

        // No Rigidbody is attached to chunk roots, so a concave (non-convex)
        // MeshCollider is perfectly valid here and is what raycasts (ground
        // detection, weapons, etc.) will hit.
        MeshCollider collider = _root.AddComponent<MeshCollider>();
        collider.sharedMesh = mesh;

        if (s.rockPrefabs != null && s.rockPrefabs.Length > 0 && s.rocksPerChunk > 0)
            ScatterRocks(coord, s);
    }

    // ─────────────────────────────────────────────────────────────────────
    //  Public height query — same signature as before, but now it's a
    //  direct analytic evaluation instead of a Terrain lookup, so it
    //  works instantly with no dependency on collider baking.
    // ─────────────────────────────────────────────────────────────────────
    public float SampleHeight(Vector3 worldPos)
    {
        return GetHeight(worldPos.x, worldPos.z, _settings);
    }

    public void Destroy()
    {
        if (_root != null) Object.Destroy(_root);
        _root = null;
    }

    // ─────────────────────────────────────────────────────────────────────
    //  MESH CONSTRUCTION
    // ─────────────────────────────────────────────────────────────────────
    private static Mesh BuildMesh(Vector3 worldOrigin, DesertChunkSettings s)
    {
        int res = Mathf.Max(2, s.meshResolution);
        float step = s.chunkSize / (float)(res - 1);
        float sampleDelta = step * 0.5f; // finite-difference step for normals

        var vertices  = new Vector3[res * res];
        var normals   = new Vector3[res * res];
        var uvs       = new Vector2[res * res];
        var triangles = new int[(res - 1) * (res - 1) * 6];

        int vi = 0;
        for (int z = 0; z < res; z++)
        {
            for (int x = 0; x < res; x++)
            {
                float localX = x * step;
                float localZ = z * step;
                float worldX = worldOrigin.x + localX;
                float worldZ = worldOrigin.z + localZ;

                float h = GetHeight(worldX, worldZ, s);

                vertices[vi] = new Vector3(localX, h, localZ);
                normals[vi]  = GetNormal(worldX, worldZ, s, sampleDelta);
                uvs[vi]      = new Vector2(worldX / s.textureTiling, worldZ / s.textureTiling);

                vi++;
            }
        }

        int ti = 0;
        vi = 0;
        for (int z = 0; z < res; z++)
        {
            for (int x = 0; x < res; x++)
            {
                if (x < res - 1 && z < res - 1)
                {
                    // Winding verified to produce an upward-facing normal
                    // under Unity's left-handed convention.
                    triangles[ti]     = vi;
                    triangles[ti + 1] = vi + res;
                    triangles[ti + 2] = vi + 1;

                    triangles[ti + 3] = vi + 1;
                    triangles[ti + 4] = vi + res;
                    triangles[ti + 5] = vi + res + 1;

                    ti += 6;
                }
                vi++;
            }
        }

        Mesh mesh = new Mesh();
        mesh.name = $"DuneMesh_{s.coord.x}_{s.coord.y}";
        mesh.indexFormat = (vertices.Length > 65000) ? IndexFormat.UInt32 : IndexFormat.UInt16;

        // Vertices must be assigned before triangles (Unity validates
        // triangle indices against the current vertex count).
        mesh.vertices = vertices;
        mesh.normals  = normals;
        mesh.uv       = uvs;
        mesh.triangles = triangles;

        mesh.RecalculateBounds();
        mesh.RecalculateTangents();

        return mesh;
    }

    // ─────────────────────────────────────────────────────────────────────
    //  HEIGHT / NORMAL — pure functions of world-space position.
    // ─────────────────────────────────────────────────────────────────────
    //  Mathf.PerlinNoise is documented to sometimes return values slightly
    //  outside [0,1]. Feeding a negative value into Mathf.Pow with a
    //  fractional exponent produces NaN, and Mathf.Clamp01(NaN) returns
    //  NaN (every comparison with NaN is false) — so a single stray sample
    //  can silently poison a vertex height/normal/bounds and manifest as
    //  flickering. Clamping BEFORE Pow/blend, not just after, is what
    //  actually prevents that.
    // ─────────────────────────────────────────────────────────────────────
    private static float GetHeight(float worldX, float worldZ, DesertChunkSettings s)
    {
        float duneScale   = Mathf.Max(0.01f, s.duneScale);
        float detailScale = Mathf.Max(0.01f, s.detailScale);

        float wx = (worldX + s.offsetX) / duneScale;
        float wz = (worldZ + s.offsetZ) / duneScale;
        float duneNoise   = Mathf.Clamp01(Mathf.PerlinNoise(wx, wz));
        float duneShaped  = Mathf.Pow(duneNoise, Mathf.Max(0.01f, s.duneShapePower));

        // Small constant offset decorrelates the ripple noise from the
        // dune noise so the two patterns don't visually line up.
        float dx = (worldX + s.offsetX) / detailScale + 31.7f;
        float dz = (worldZ + s.offsetZ) / detailScale + 91.3f;
        float detailNoise = Mathf.Clamp01(Mathf.PerlinNoise(dx, dz));

        float detailW = Mathf.Clamp01(s.detailWeight);
        float duneW   = 1f - detailW;

        float combined01 = Mathf.Clamp01(duneShaped * duneW + detailNoise * detailW);
        return combined01 * s.amplitude;
    }

    private static Vector3 GetNormal(float worldX, float worldZ, DesertChunkSettings s, float sampleDelta)
    {
        float hL = GetHeight(worldX - sampleDelta, worldZ, s);
        float hR = GetHeight(worldX + sampleDelta, worldZ, s);
        float hD = GetHeight(worldX, worldZ - sampleDelta, s);
        float hU = GetHeight(worldX, worldZ + sampleDelta, s);

        Vector3 normal = new Vector3(hL - hR, 2f * sampleDelta, hD - hU);
        return normal.sqrMagnitude > 0.0001f ? normal.normalized : Vector3.up;
    }

    // ─────────────────────────────────────────────────────────────────────
    //  MATERIAL — guarantees we never fall back to Unity's default/missing
    //  shader (a common source of "flickering pink/magenta" reports).
    // ─────────────────────────────────────────────────────────────────────
    private static Material ResolveMaterial(DesertChunkSettings s)
    {
        if (s.sandMaterial != null) return s.sandMaterial;

        if (!_hasWarnedMissingMaterial)
        {
            Debug.LogWarning("[DesertChunk] No sand material assigned on DesertChunkManager — " +
                              "using a generated fallback so chunks don't render with a missing shader. " +
                              "Assign one in the Inspector for proper visuals.");
            _hasWarnedMissingMaterial = true;
        }

        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        if (shader == null) shader = Shader.Find("Diffuse");

        Material fallback = new Material(shader);
        Color sandColor = new Color(0.87f, 0.75f, 0.52f);
        if (fallback.HasProperty("_BaseColor")) fallback.SetColor("_BaseColor", sandColor);
        else if (fallback.HasProperty("_Color")) fallback.SetColor("_Color", sandColor);

        return fallback;
    }

    // ─────────────────────────────────────────────────────────────────────
    //  ROCK SCATTER — placed via the same analytic height function used to
    //  build the mesh, so there's no dependency on collider baking timing.
    //  Rotation and scale are applied on top of each prefab's own values,
    //  so imported models (e.g. trees with a baked X = -90 root rotation)
    //  stay upright.
    // ─────────────────────────────────────────────────────────────────────
    private void ScatterRocks(Vector2Int coord, DesertChunkSettings s)
    {
        GameObject rockParent = new GameObject($"Rocks_{coord.x}_{coord.y}");
        rockParent.transform.SetParent(_root.transform, worldPositionStays: false);
        rockParent.transform.localPosition = Vector3.zero;

        Random.State prevState = Random.state;
        Random.InitState(s.seed + coord.x * 49157 + coord.y * 98317);

        for (int i = 0; i < s.rocksPerChunk; i++)
        {
            float localX = Random.Range(0f, s.chunkSize);
            float localZ = Random.Range(0f, s.chunkSize);

            float worldX = _worldOrigin.x + localX;
            float worldZ = _worldOrigin.z + localZ;
            float worldY = GetHeight(worldX, worldZ, s);

            GameObject prefab = s.rockPrefabs[Random.Range(0, s.rockPrefabs.Length)];
            if (prefab == null) continue;

            // Random yaw applied ON TOP of the prefab's own rotation
            Quaternion yaw = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
            Quaternion rotation = yaw * prefab.transform.rotation;

            GameObject rock = Object.Instantiate(
                prefab,
                new Vector3(worldX, worldY, worldZ),
                rotation,
                rockParent.transform);

            // Multiply the prefab's own scale instead of overwriting it
            rock.transform.localScale = prefab.transform.localScale * Random.Range(s.minRockScale, s.maxRockScale);
        }

        Random.state = prevState;
    }
}