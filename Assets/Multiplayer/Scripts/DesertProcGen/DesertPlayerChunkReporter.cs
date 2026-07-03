using System.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

public class DesertPlayerChunkReporter : NetworkBehaviour
{
    [Header("Scene")]
    [SerializeField] private string desertSceneName    = "Desert";
    [SerializeField] private float  initialReportDelay = 1f;

    [Header("Chunk Recheck Hysteresis")]
    [Tooltip("Minimum distance the player must move before we even check " +
             "whether their chunk coordinate changed. Filters out physics " +
             "jitter that would otherwise cause chunks to thrash near a boundary.")]
    [SerializeField] private float minMoveDistanceToRecheck = 5f;

    [Header("Ground Detection")]
    [SerializeField] private float    rayStartHeight = 1000f;
    [SerializeField] private float    maxRayDistance  = 5000f;
    [SerializeField] private float    groundTimeout   = 15f;
    [SerializeField] private string[] excludeLayersFromGroundRay = { "LocalPlayer", "RemotePlayer", "GunLayer" };

    private DesertChunkManager _manager;
    private Vector2Int         _lastReportedChunk = new Vector2Int(int.MaxValue, int.MaxValue);
    private Vector3             _lastCheckedPosition;
    private bool                _ready;
    private bool                _sceneListenerRegistered;
    private Rigidbody           _rb;

    // ─────────────────────────────────────────────────────────────────────────
    public override void OnNetworkSpawn()
    {
        if (!IsOwner)
        {
            enabled = false;
            return;
        }

        Debug.Log($"[DesertPlayerChunkReporter] OnNetworkSpawn — scene '{SceneManager.GetActiveScene().name}'");

        _rb = GetComponent<Rigidbody>();
        if (_rb == null)
            Debug.LogWarning("[DesertPlayerChunkReporter] No Rigidbody found — player won't be frozen while terrain generates.");

        if (!_sceneListenerRegistered)
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            _sceneListenerRegistered  = true;
        }

        if (SceneManager.GetActiveScene().name == desertSceneName)
            StartCoroutine(SetupSequence());
    }

    public override void OnNetworkDespawn()
    {
        if (!IsOwner) return;

        SceneManager.sceneLoaded -= OnSceneLoaded;
        _sceneListenerRegistered  = false;
        _ready                    = false;
        _manager                  = null;

        UnfreezePlayer();
    }

    // ─────────────────────────────────────────────────────────────────────────
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != desertSceneName) return;

        Debug.Log("[DesertPlayerChunkReporter] Desert scene detected — starting setup.");

        _ready   = false;
        _manager = null;
        _lastReportedChunk = new Vector2Int(int.MaxValue, int.MaxValue);

        StartCoroutine(SetupSequence());
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Freeze → find manager → report chunk → wait for terrain via raycast → unfreeze
    // ─────────────────────────────────────────────────────────────────────────
    private IEnumerator SetupSequence()
    {
        FreezePlayer();

        Debug.Log("[DesertPlayerChunkReporter] Searching for DesertChunkManager...");
        float elapsed = 0f;
        const float findTimeout = 15f;

        while (elapsed < findTimeout)
        {
            _manager = FindObjectOfType<DesertChunkManager>();
            if (_manager != null && _manager.IsSpawned) break;
            elapsed += Time.deltaTime;
            yield return null;
        }

        if (_manager == null || !_manager.IsSpawned)
        {
            Debug.LogError("[DesertPlayerChunkReporter] Timed out finding DesertChunkManager!");
            UnfreezePlayer();
            yield break;
        }

        yield return new WaitForSeconds(initialReportDelay);

        _ready = true;
        _lastCheckedPosition = transform.position;
        ForceReport();

        // Wait for terrain to exist under the player — the raycast simply
        // won't hit anything until generation and collider baking are done,
        // so this naturally handles both without a guessed fixed delay.
        yield return StartCoroutine(GroundPlayer());

        UnfreezePlayer();
    }

    // ─────────────────────────────────────────────────────────────────────────
    private IEnumerator GroundPlayer()
    {
        LayerMask groundMask = BuildGroundLayerMask();
        Vector3   rayOrigin  = new Vector3(transform.position.x, rayStartHeight, transform.position.z);

        float elapsed = 0f;

        while (elapsed < groundTimeout)
        {
            if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, maxRayDistance, groundMask))
            {
                transform.position = hit.point + Vector3.up * 2f;
                Debug.Log($"[DesertPlayerChunkReporter] Grounded at {transform.position} (hit '{hit.collider.name}')");
                yield break;
            }

            elapsed += Time.deltaTime;
            yield return null;
        }

        Debug.LogWarning("[DesertPlayerChunkReporter] Timed out waiting for terrain collider — player may still be floating.");
    }

    private LayerMask BuildGroundLayerMask()
    {
        int mask = ~0;
        foreach (string layerName in excludeLayersFromGroundRay)
        {
            int layer = LayerMask.NameToLayer(layerName);
            if (layer != -1)
                mask &= ~(1 << layer);
        }
        return mask;
    }

    // ─────────────────────────────────────────────────────────────────────────
    private void Update()
    {
        if (!IsOwner || !_ready || _manager == null) return;

        // Hysteresis: skip the coordinate check entirely unless the player has
        // moved a meaningful distance. This is what stops physics jitter at a
        // chunk boundary from spamming generate/destroy.
        if (Vector3.Distance(transform.position, _lastCheckedPosition) < minMoveDistanceToRecheck)
            return;

        _lastCheckedPosition = transform.position;

        Vector2Int current = _manager.WorldToChunkCoord(transform.position);
        if (current == _lastReportedChunk) return;

        _lastReportedChunk = current;
        Debug.Log($"[DesertPlayerChunkReporter] Chunk changed — reporting {current}");
        _manager.ReportPlayerChunkServerRpc(current);
    }

    // ─────────────────────────────────────────────────────────────────────────
    public void ForceReport()
    {
        if (!IsOwner || _manager == null) return;

        _lastReportedChunk   = new Vector2Int(int.MaxValue, int.MaxValue);
        _lastCheckedPosition = transform.position;

        Vector2Int current = _manager.WorldToChunkCoord(transform.position);
        _lastReportedChunk = current;

        Debug.Log($"[DesertPlayerChunkReporter] ForceReport — sending chunk {current}");
        _manager.ReportPlayerChunkServerRpc(current);
    }

    // ─────────────────────────────────────────────────────────────────────────
    private void FreezePlayer()
    {
        if (_rb == null) return;
        _rb.velocity        = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;
        _rb.isKinematic     = true;
        Debug.Log("[DesertPlayerChunkReporter] Player frozen.");
    }

    private void UnfreezePlayer()
    {
        if (_rb == null) return;
        _rb.isKinematic = false;
        Debug.Log("[DesertPlayerChunkReporter] Player unfrozen.");
    }
}