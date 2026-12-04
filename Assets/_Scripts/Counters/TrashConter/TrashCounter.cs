using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.Netcode;
using System;

public class TrashCounter : BaseCounter
{
    public static event EventHandler OnAnyObjectTrashed;

    new public static void ResetStaticData()
    {
        OnAnyObjectTrashed = null;
    }
    public override void Interact(Player player)
    {
        if (player.HasKitchenObject())
        {
            KitchenObject kitchenObject = player.GetKitchenObject();
            //An empty plate is not food, so it doesn't attract rats
            bool isFood = !kitchenObject.TryGetPlate(out PlateKitchenObject plate) || plate.GetKitchenObjectSOList().Count > 0;
            KitchenObject.DestroyKitchenObject(kitchenObject);

            InteractLogicServerRpc(isFood ? 1 : 0);
        }
        else if (CustomerManager.Instance != null && CustomerManager.Instance.IsCarryingDishes(player.OwnerClientId))
        {
            //Served dishes on the tray are counted by CustomerManager
            CustomerManager.Instance.TrashTrayDishes();
            InteractLogicServerRpc(0);
        }
    }

    [Rpc(SendTo.Server)]
    private void InteractLogicServerRpc(int foodTrashed)
    {
        if (RushEconomy.Instance != null)
        {
            RushEconomy.Instance.RegisterTrashedFood(Mathf.Clamp(foodTrashed, 0, 1));
        }
        InteractLogicClientRpc();
    }

    [ClientRpc]
    private void InteractLogicClientRpc()
    {
        OnAnyObjectTrashed?.Invoke(this, EventArgs.Empty);
    }
}
