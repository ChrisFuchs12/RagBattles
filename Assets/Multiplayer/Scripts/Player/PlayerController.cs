using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(ClientNetworkTransform))]
[RequireComponent(typeof(Rigidbody))]
public class PlayerController : NetworkBehaviour
{
    [Header("Movement")]
    public float moveSpeed = 5f;        // Top speed in any direction
    public float acceleration = 50f;    // How fast you start, stop and turn
    [Range(0f, 1f)]
    public float airControl = 0.3f;     // Share of acceleration while airborne
    public float jumpSpeed = 5f;        // Upward speed given by a jump

    [Header("Ragdoll")]
    public Transform ragdollRoot;       // Drag "Rig" here
    public SphereCollider groundSphere; // Drag "Sphere" here
    public LayerMask groundMask;        // Tick only "Ground"
    public float groundCheckMargin = 0.08f;

    private Rigidbody rb;
    private Rigidbody[] bodies;
    private bool isGrounded;
    private bool jumpQueued;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        // Every ragdoll part, plus this object's Rigidbody even if it sits outside Rig
        var parts = new System.Collections.Generic.HashSet<Rigidbody>(
            ragdollRoot.GetComponentsInChildren<Rigidbody>());
        parts.Add(rb);
        bodies = new Rigidbody[parts.Count];
        parts.CopyTo(bodies);
        SetUpGroundSphere();
    }

    private void Start()
    {
        rb.isKinematic = !IsOwner; // No physics for non-owned players
    }

    private void SetUpGroundSphere()
    {
        // Hide the ball but keep its collider
        MeshRenderer mesh = groundSphere.GetComponent<MeshRenderer>();
        if (mesh != null) mesh.enabled = false;

        int ball = LayerMask.NameToLayer("PlayerBall");
        int ground = LayerMask.NameToLayer("Ground");
        if (ball < 0 || ground < 0)
        {
            Debug.LogError("Add layers called PlayerBall and Ground", this);
            return;
        }

        // The ball collides with Ground and nothing else
        groundSphere.gameObject.layer = ball;
        for (int layer = 0; layer < 32; layer++)
            Physics.IgnoreLayerCollision(ball, layer, layer != ground);
    }

    private void Update()
    {
        // Read key presses here so none get missed between physics steps
        if (IsOwner && Input.GetKeyDown(KeyCode.Space) && isGrounded)
            jumpQueued = true;
    }

    private void FixedUpdate()
    {
        if (!IsOwner) return;

        CheckGround();
        HandleMovement();
    }

    private void CheckGround()
    {
        Bounds b = groundSphere.bounds;
        isGrounded = Physics.CheckSphere(b.center, b.extents.y + groundCheckMargin,
                                         groundMask, QueryTriggerInteraction.Ignore);
    }

    private void HandleMovement()
    {
        // Flattened so a leaning ragdoll doesn't push into the floor or sky
        Vector3 forward = Vector3.ProjectOnPlane(rb.transform.forward, Vector3.up).normalized;
        Vector3 right = Vector3.ProjectOnPlane(rb.transform.right, Vector3.up).normalized;

        Vector3 input = Vector3.zero;
        if (Input.GetKey(KeyCode.W)) input += forward;
        if (Input.GetKey(KeyCode.S)) input -= forward;
        if (Input.GetKey(KeyCode.A)) input -= right;
        if (Input.GetKey(KeyCode.D)) input += right;

        // Diagonals are no faster than straight lines
        Vector3 target = input.normalized * moveSpeed;

        // In the air with no keys held, keep your momentum
        if (isGrounded || input != Vector3.zero)
        {
            float rate = isGrounded ? acceleration : acceleration * airControl;
            Vector3 current = HorizontalVelocity();
            Vector3 next = Vector3.MoveTowards(current, target, rate * Time.fixedDeltaTime);
            ChangeAllVelocities(next - current);
        }

        if (jumpQueued)
        {
            if (isGrounded) ChangeAllVelocities(Vector3.up * jumpSpeed);
            jumpQueued = false;
        }
    }

    // Average horizontal velocity of the whole ragdoll
    private Vector3 HorizontalVelocity()
    {
        Vector3 momentum = Vector3.zero;
        float mass = 0f;
        foreach (Rigidbody body in bodies)
        {
            if (body.isKinematic) continue;
            momentum += body.velocity * body.mass;
            mass += body.mass;
        }
        Vector3 v = mass > 0f ? momentum / mass : Vector3.zero;
        return new Vector3(v.x, 0f, v.z);
    }

    private void ChangeAllVelocities(Vector3 change)
    {
        foreach (Rigidbody body in bodies)
            body.AddForce(change, ForceMode.VelocityChange);
    }
}
