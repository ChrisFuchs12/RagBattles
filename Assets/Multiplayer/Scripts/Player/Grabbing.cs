using Unity.Netcode;
using UnityEngine;

// Put on each hand, alongside its Rigidbody and a trigger collider
[RequireComponent(typeof(Rigidbody))]
public class Grabbing : NetworkBehaviour
{
    public Animator animator;
    public int isLeftOrRight;       // 0 = left hand (Q), 1 = right hand (E)

    private Rigidbody rb;
    private GrabbableItem itemInReach;
    private GrabbableItem wanted;   // Item we've asked the host for
    private FixedJoint grip;

    private void Start()
    {
        rb = GetComponent<Rigidbody>();
    }

    private void Update()
    {
        if (!IsOwner) return;

        KeyCode key = isLeftOrRight == 0 ? KeyCode.Q : KeyCode.E;
        string hand = isLeftOrRight == 0 ? "LeftHand" : "RightHand";

        if (Input.GetKeyDown(key)) animator.SetBool(hand, true);

        if (Input.GetKey(key))
        {
            // Ask for the first item the hand reaches
            if (wanted == null && itemInReach != null)
            {
                wanted = itemInReach;
                wanted.RequestGrabServerRpc();
            }

            // Attach once the host says it's ours
            if (grip == null && wanted != null && wanted.IsHeldByMe &&
                wanted.GetComponent<FixedJoint>() == null)
            {
                grip = wanted.gameObject.AddComponent<FixedJoint>();
                grip.connectedBody = rb;
            }
        }

        if (Input.GetKeyUp(key))
        {
            animator.SetBool(hand, false);
            if (grip != null)
            {
                Destroy(grip);
                wanted.ReleaseServerRpc();
            }
            else if (wanted != null && wanted.GetComponent<FixedJoint>() == null)
            {
                wanted.ReleaseServerRpc(); // Let go before the host replied
            }
            grip = null;
            wanted = null;
        }
    }

    private void OnTriggerStay(Collider other)
    {
        Rigidbody body = other.attachedRigidbody;
        if (body != null && body.TryGetComponent(out GrabbableItem item)) itemInReach = item;
    }

    private void OnTriggerExit(Collider other)
    {
        Rigidbody body = other.attachedRigidbody;
        if (body != null && itemInReach != null && body.gameObject == itemInReach.gameObject)
            itemInReach = null;
    }
}