using UnityEngine;

public class controllAnimator : MonoBehaviour
{
    public Animator animator;
    public string idleStateName = "Idle"; // Must match your idle state in the Animator

    void Update()
    {
        // Running animation is for forwards only
        animator.SetBool("Walking", Input.GetKey(KeyCode.W));

        // Cut straight to idle, without waiting for the run loop to finish
        if (Input.GetKeyUp(KeyCode.W))
        {
            animator.Play(idleStateName, 0, 0f);
        }

        if (Input.GetMouseButtonDown(1))
        {
            animator.SetBool("RightHand", true);
        }

        if (Input.GetMouseButtonUp(1))
        {
            animator.SetBool("RightHand", false);
        }
    }
}
