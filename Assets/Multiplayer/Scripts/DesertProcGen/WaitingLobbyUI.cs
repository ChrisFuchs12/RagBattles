using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

// ─────────────────────────────────────────────────────────────────────────────
//  WaitingLobbyUI.cs
//  Attach to a UI manager GameObject in GameScene (the waiting lobby).
//  Shows the Play button only to the host — clients see a waiting message.
// ─────────────────────────────────────────────────────────────────────────────
public class WaitingLobbyUI : MonoBehaviour
{
    [Header("UI")]
    [SerializeField] private Button          playButton;
    [SerializeField] private TextMeshProUGUI waitingText;

    private void Start()
    {
        if (NetworkManager.Singleton == null) return;

        bool isHost = NetworkManager.Singleton.IsHost;

        // Only the host sees the Play button
        if (playButton != null)
        {
            playButton.gameObject.SetActive(isHost);
            playButton.onClick.RemoveAllListeners();
            playButton.onClick.AddListener(OnPlayPressed);
        }

        // Clients see a waiting message instead
        if (waitingText != null)
            waitingText.gameObject.SetActive(!isHost);
    }

    private void OnPlayPressed()
    {
        if (RelayTest.Instance == null)
        {
            Debug.LogError("WaitingLobbyUI: RelayTest.Instance is null — cannot start game.");
            return;
        }

        RelayTest.Instance.StartGameAsync();
    }
}
