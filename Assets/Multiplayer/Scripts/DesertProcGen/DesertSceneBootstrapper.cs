using System.Collections;
using Unity.Netcode;
using UnityEngine;

public class DesertSceneBootstrapper : MonoBehaviour
{
    private void Start()
    {
        StartCoroutine(BootRoutine());
    }

    private IEnumerator BootRoutine()
    {
        Debug.Log("[DesertSceneBootstrapper] Boot started — locking cursor.");
        LockCursor();

        // Keep locking cursor every frame for 2 seconds to cover the transition window
        float elapsed = 0f;
        while (elapsed < 2f)
        {
            LockCursor();
            elapsed += Time.deltaTime;
            yield return null;
        }

        Debug.Log("[DesertSceneBootstrapper] Boot complete — cursor locked.");
        LockCursor();
    }

    private void LockCursor()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible   = false;
    }
}
