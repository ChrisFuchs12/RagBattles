using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

// Put on the root of every grabbable item prefab
[RequireComponent(typeof(NetworkObject), typeof(ClientNetworkTransform), typeof(NetworkRigidbody))]
public class GrabbableItem : NetworkBehaviour
{
    private const ulong Nobody = ulong.MaxValue;
    private readonly NetworkVariable<ulong> holder = new NetworkVariable<ulong>(Nobody);

    public System.Action onFirstGrab;           // Used by the chunk that spawned it (host only)
    public bool Taken { get; private set; }     // Host only

    // True once the host has given this player the item
    public bool IsHeldByMe => IsOwner && holder.Value == NetworkManager.LocalClientId;

    public override void OnNetworkSpawn()
    {
        gameObject.tag = "Item";
    }

    [ServerRpc(RequireOwnership = false)]
    public void RequestGrabServerRpc(ServerRpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        bool free = holder.Value == Nobody || holder.Value == sender ||
                    !NetworkManager.ConnectedClients.ContainsKey(holder.Value);
        if (!free) return;

        holder.Value = sender;
        NetworkObject.ChangeOwnership(sender);  // The holder now simulates it

        if (!Taken) onFirstGrab?.Invoke();
        Taken = true;
    }

    [ServerRpc(RequireOwnership = false)]
    public void ReleaseServerRpc(ServerRpcParams rpc = default)
    {
        if (holder.Value == rpc.Receive.SenderClientId) holder.Value = Nobody;
    }
}
