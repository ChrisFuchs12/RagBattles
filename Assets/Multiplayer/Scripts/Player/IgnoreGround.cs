using UnityEngine;

// Add to every leg and foot object that has a collider
public class IgnoreGround : MonoBehaviour
{
    private void OnCollisionEnter(Collision collision)
    {
        if (collision.gameObject.layer != LayerMask.NameToLayer("Ground")) return;

        // From now on, this part passes through that piece of ground
        Physics.IgnoreCollision(collision.GetContact(0).thisCollider, collision.collider);
    }
}