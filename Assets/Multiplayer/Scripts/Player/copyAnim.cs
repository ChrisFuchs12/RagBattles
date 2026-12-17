using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class copyAnim : MonoBehaviour
{
    public Transform target;
    private ConfigurableJoint joint;

    private Quaternion startingRotation;
    void Start()
    {
        joint = GetComponent<ConfigurableJoint>();
        startingRotation = transform.localRotation;
    }


    void FixedUpdate()
    {
        joint.SetTargetRotationLocal(target.localRotation, startingRotation);
    }
}
