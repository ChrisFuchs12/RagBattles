using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public class DesertChunkManager : NetworkBehaviour
{
    [Header("Chunk Settings")]
    [SerializeField] private int   chunkSize      = 200;
    [SerializeField] private int   viewDistance   = 2;

    [Header("Mesh Settings")]
    [Tooltip("Vertices per side of each chunk's mesh grid. Cost scales with " +
             "the square of this value — 65 is a good default; raise it for " +
             "smoother terrain if you have headroom, lower it if many chunks " +
             "are visible at once (viewDistance 2 = up to 25 concurrent chunks).")]
    [SerializeField] private int   meshResolution = 65;

    [Header("Dune Settings")]
    [SerializeField] private float duneScale      = 80f;
    [SerializeField] private float duneShapePower = 1.5f;
    [SerializeField] private float detailScale    = 25f;
    [SerializeField, Range(0f, 1f)] private float detailWeight = 0.15f;
    [SerializeField] private float amplitude      = 35f;
    [SerializeField] private float textureTiling  = 40f;

    [Header("Object Scatter (trees / bushes / rocks)")]
    [SerializeField] private GameObject[] rockPrefabs;
    [Tooltip("Number of placement ATTEMPTS per chunk. Not all are kept — the " +
             "forest density map rejects many of them in open areas. Raise " +
             "this (e.g. 150-400) for thicker forests.")]
    [SerializeField] private int   rocksPerChunk  = 200;
    [SerializeField] private float minRockScale   = 0.8f;
    [SerializeField] private float maxRockScale   = 1.4f;

    [Header("Items")]
    [SerializeField] private SpawnableItem[] items;

    [Header("Forest Density")]
    [Tooltip("World units per forest-noise cycle. Bigger = larger forests and " +
             "larger clearings between them.")]
    [SerializeField] private float forestScale = 150f;

    [Tooltip("Noise value where forest begins. Higher = fewer, smaller forests. " +
             "Lower = more of the world is forest.")]
    [SerializeField, Range(0f, 1f)] private float forestThreshold = 0.5f;

    [Tooltip("How gradually density fades at forest edges. Small = hard edges, " +
             "larger = a soft, sparse fringe of trees and bushes.")]
    [SerializeField, Range(0.01f, 0.5f)] private float forestEdgeSoftness = 0.12f;

    [Tooltip("Chance (0-1) to keep a placement attempt in open ground outside " +
             "forests. 0 = completely bare clearings, 0.05 = a few lone trees.")]
    [SerializeField, Range(0f, 1f)] private float outsideForestDensity = 0.05f;

    [Tooltip("Minimum distance between objects within the same chunk.")]
    [SerializeField] private float minSpacing = 3f;

    [Header("Material")]
    [SerializeField] private Material sandMaterial;

    [Header("Seed")]
    [SerializeField] private int seed = 42;

    [Header("Chunk Lifecycle")]
    [Tooltip("Seconds a chunk is kept alive after its last player leaves range, " +
             "before actually being destroyed. Prevents rapid destroy/recreate " +
             "thrashing if a player idles near a chunk boundary.")]
    [SerializeField] private float chunkDestroyGracePeriod = 3f;

    // Server-only state
    private readonly HashSet<string>          _takenItems      = new();
    private Dictionary<Vector2Int, int>       _chunkRefCount   = new();
    private Dictionary<Vector2Int, Coroutine> _pendingDestroys = new();
    private Dictionary<ulong, Vector2Int>     _playerChunks    = new();

    // Local state on every instance (host included) — what's actually rendered
    private Dictionary<Vector2Int, DesertChunk> _localChunks = new();

    // World-seed noise offset — computed once and reused for every chunk,
    // rather than re-derived from the seed on every BuildSettings() call.
    private float _worldOffsetX;
    private float _worldOffsetZ;
    private bool  _worldOffsetComputed;

    // ─────────────────────────────────────────────────────────────────────────
    public override void OnNetworkSpawn()
    {
        Debug.Log($"[DesertChunkManager] OnNetworkSpawn — IsServer:{IsServer} IsClient:{IsClient}");

        if (IsServer)
        {
            NetworkManager.Singleton.OnClientConnectedCallback  += OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;

            foreach (var client in NetworkManager.Singleton.ConnectedClientsList)
            {
                Debug.Log($"[DesertChunkManager] Registering already-connected client {client.ClientId}");
                OnClientConnected(client.ClientId);
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer)
        {
            NetworkManager.Singleton.OnClientConnectedCallback  -= OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;

            foreach (var co in _pendingDestroys.Values)
                if (co != null) StopCoroutine(co);
            _pendingDestroys.Clear();
        }

        foreach (var chunk in _localChunks.Values)
            chunk.Destroy();
        _localChunks.Clear();
    }

    // ─────────────────────────────────────────────────────────────────────────
    private void OnClientConnected(ulong clientId)
    {
        Debug.Log($"[DesertChunkManager] OnClientConnected: {clientId}");
        _playerChunks[clientId] = new Vector2Int(int.MaxValue, int.MaxValue);
    }

    private void OnClientDisconnected(ulong clientId)
    {
        Debug.Log($"[DesertChunkManager] OnClientDisconnected: {clientId}");
        if (!_playerChunks.TryGetValue(clientId, out Vector2Int lastCoord)) return;

        foreach (Vector2Int coord in GetChunksAround(lastCoord))
            DecrementChunk(coord);

        _playerChunks.Remove(clientId);
    }

    // ─────────────────────────────────────────────────────────────────────────
    [ServerRpc(RequireOwnership = false)]
    public void ReportPlayerChunkServerRpc(Vector2Int newCoord, ServerRpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        Debug.Log($"[DesertChunkManager] ReportPlayerChunkServerRpc from client {clientId} — coord {newCoord}");

        if (!_playerChunks.ContainsKey(clientId))
        {
            Debug.LogWarning($"[DesertChunkManager] Client {clientId} not yet in _playerChunks — registering now.");
            _playerChunks[clientId] = new Vector2Int(int.MaxValue, int.MaxValue);
        }

        Vector2Int oldCoord = _playerChunks[clientId];
        if (newCoord == oldCoord) return;

        _playerChunks[clientId] = newCoord;

        HashSet<Vector2Int> oldSet = GetChunksAround(oldCoord);
        HashSet<Vector2Int> newSet = GetChunksAround(newCoord);

        foreach (Vector2Int coord in newSet)
            if (!oldSet.Contains(coord))
                IncrementChunk(coord);

        foreach (Vector2Int coord in oldSet)
            if (!newSet.Contains(coord))
                DecrementChunk(coord);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Ref counting with DEBOUNCED destruction. A chunk only actually gets
    //  destroyed after chunkDestroyGracePeriod seconds at zero players — if a
    //  player re-enters within that window (e.g. jitter flicking the reported
    //  coordinate back and forth), destruction is cancelled and the existing
    //  chunk is kept exactly as-is. This is what stops the flicker.
    // ─────────────────────────────────────────────────────────────────────────
    private void IncrementChunk(Vector2Int coord)
    {
        if (_pendingDestroys.TryGetValue(coord, out Coroutine pending))
        {
            if (pending != null) StopCoroutine(pending);
            _pendingDestroys.Remove(coord);
            Debug.Log($"[DesertChunkManager] Cancelled pending destroy for chunk {coord}");
        }

        bool isNew = !_chunkRefCount.ContainsKey(coord);
        if (isNew) _chunkRefCount[coord] = 0;

        _chunkRefCount[coord]++;

        if (isNew)
        {
            Debug.Log($"[DesertChunkManager] Requesting GenerateChunkClientRpc for {coord}");
            GenerateChunkClientRpc(coord.x, coord.y);
        }
    }

    private void DecrementChunk(Vector2Int coord)
    {
        if (!_chunkRefCount.ContainsKey(coord)) return;

        _chunkRefCount[coord]--;

        if (_chunkRefCount[coord] <= 0 && !_pendingDestroys.ContainsKey(coord))
        {
            Coroutine co = StartCoroutine(DelayedDestroy(coord));
            _pendingDestroys[coord] = co;
            Debug.Log($"[DesertChunkManager] Chunk {coord} scheduled for destroy in {chunkDestroyGracePeriod}s");
        }
    }

    private IEnumerator DelayedDestroy(Vector2Int coord)
    {
        yield return new WaitForSeconds(chunkDestroyGracePeriod);

        _pendingDestroys.Remove(coord);

        if (_chunkRefCount.TryGetValue(coord, out int count) && count <= 0)
        {
            _chunkRefCount.Remove(coord);
            Debug.Log($"[DesertChunkManager] Grace period expired — destroying chunk {coord}");
            DestroyChunkClientRpc(coord.x, coord.y);
        }
        else
        {
            Debug.Log($"[DesertChunkManager] Chunk {coord} reclaimed before grace period — kept alive.");
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    [ClientRpc]
    private void GenerateChunkClientRpc(int cx, int cz)
    {
        Vector2Int coord = new Vector2Int(cx, cz);

        if (_localChunks.ContainsKey(coord))
        {
            Debug.Log($"[DesertChunkManager] Chunk {coord} already exists locally — skipping.");
            return;
        }

        DesertChunkSettings settings = BuildSettings(coord);
        _localChunks[coord] = new DesertChunk(coord, settings);
        Debug.Log($"[DesertChunkManager] Chunk {coord} generated.");
    }

    [ClientRpc]
    private void DestroyChunkClientRpc(int cx, int cz)
    {
        Vector2Int coord = new Vector2Int(cx, cz);
        if (!_localChunks.TryGetValue(coord, out DesertChunk chunk)) return;

        chunk.Destroy();
        _localChunks.Remove(coord);
    }

    // ─────────────────────────────────────────────────────────────────────────
    private HashSet<Vector2Int> GetChunksAround(Vector2Int center)
    {
        HashSet<Vector2Int> set = new();
        if (center.x == int.MaxValue) return set;

        for (int x = -viewDistance; x <= viewDistance; x++)
        for (int z = -viewDistance; z <= viewDistance; z++)
            set.Add(new Vector2Int(center.x + x, center.y + z));

        return set;
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  World-seed offset is derived once from `seed` and reused for every
    //  chunk (it shifts where in the infinite Perlin field we sample, not
    //  a per-chunk value — per-chunk variation already comes from world XZ).
    // ─────────────────────────────────────────────────────────────────────────
    private void EnsureWorldOffset()
    {
        if (_worldOffsetComputed) return;

        Random.State prev = Random.state;
        Random.InitState(seed);
        _worldOffsetX = Random.Range(0f, 99999f);
        _worldOffsetZ = Random.Range(0f, 99999f);
        Random.state = prev;

        _worldOffsetComputed = true;
    }

    private DesertChunkSettings BuildSettings(Vector2Int coord)
    {
        EnsureWorldOffset();

        return new DesertChunkSettings
        {
            coord          = coord,
            chunkSize      = chunkSize,
            meshResolution = Mathf.Max(2, meshResolution),
            duneScale      = Mathf.Max(0.01f, duneScale),
            duneShapePower = Mathf.Max(0.01f, duneShapePower),
            detailScale    = Mathf.Max(0.01f, detailScale),
            detailWeight   = Mathf.Clamp01(detailWeight),
            amplitude      = amplitude,
            textureTiling  = Mathf.Max(0.01f, textureTiling),
            offsetX        = _worldOffsetX,
            offsetZ        = _worldOffsetZ,
            rockPrefabs    = rockPrefabs,
            items          = items,
            isServer       = IsServer,
            takenItems     = _takenItems,
            rocksPerChunk  = rocksPerChunk,
            minRockScale   = minRockScale,
            maxRockScale   = maxRockScale,

            forestScale          = Mathf.Max(1f, forestScale),
            forestThreshold      = Mathf.Clamp01(forestThreshold),
            forestEdgeSoftness   = Mathf.Clamp(forestEdgeSoftness, 0.01f, 0.5f),
            outsideForestDensity = Mathf.Clamp01(outsideForestDensity),
            minSpacing           = Mathf.Max(0f, minSpacing),

            sandMaterial   = sandMaterial,
            seed           = seed
        };
    }

    // Analytic ground height at any world XZ — used as a fall-through safety net.
    private DesertChunkSettings _heightSettings;

    public float GetGroundHeight(float worldX, float worldZ)
    {
        if (_heightSettings == null)
            _heightSettings = BuildSettings(Vector2Int.zero);

        return DesertChunk.GetHeight(worldX, worldZ, _heightSettings);
    }

    public Vector2Int WorldToChunkCoord(Vector3 worldPos)
    {
        return new Vector2Int(
            Mathf.FloorToInt(worldPos.x / chunkSize),
            Mathf.FloorToInt(worldPos.z / chunkSize));
    }
}