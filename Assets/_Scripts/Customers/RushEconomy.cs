using System;
using Unity.Netcode;
using UnityEngine;

//Shared team resources (GDD section 14): money earned by serving plates during the day, spent on traps,
//and the ammo reserve the leftover food turns into at dusk.
public class RushEconomy : NetworkBehaviour
{
    //---------------SINGLETON NETCODE-----------------
    public static RushEconomy Instance { get; private set; }

    //---------------EVENTS-----------------
    public event EventHandler OnMoneyChanged;
    public event EventHandler<OnMoneyEarnedEventArgs> OnMoneyEarned;
    public class OnMoneyEarnedEventArgs : EventArgs
    {
        public int amount;
        public bool hadTip;
        public Vector3 position;
    }

    public event EventHandler OnAmmoReserveChanged;

    //Every client, at dusk: what happened to the day's food
    public event EventHandler<OnSurplusConvertedEventArgs> OnSurplusConverted;
    public class OnSurplusConvertedEventArgs : EventArgs
    {
        public int foodProduced;
        public int foodSold;
        public int foodSurplus;
        public int foodTrashed;
        public int ammoReceived;
    }

    //---------------FIELDS-----------------
    [Header("Plate price")]
    [SerializeField] private int moneyPerIngredient = 5;
    [Tooltip("Tip over the order price when the customer was still Normal / Faminto")]
    [SerializeField, Range(0f, 1f)] private float normalTip = 0.5f;
    [SerializeField, Range(0f, 1f)] private float famintoTip = 0.25f;

    [Header("Leftovers -> ammo")]
    [Tooltip("Ammo units each unsold food item turns into at dusk. One unit fills a weapon like its best ammo ingredient")]
    [SerializeField, Min(0)] private int ammoPerSurplusFood = 2;

    //---------------NETWORK VARIABLES-----------------
    private NetworkVariable<int> money = new NetworkVariable<int>(0);
    private NetworkVariable<int> earnedByPlate = new NetworkVariable<int>(0);
    private NetworkVariable<int> ammoReserve = new NetworkVariable<int>(0);

    //---------------PRIVATE VARIABLES-----------------
    private int servedAtDayStart;
    //Trash attracts rats: counted all day, handed to RatManager at dusk
    private int foodTrashedToday;
    private int foodTrashedLastDay;

    //---------------UNITY METHODS-----------------
    private void Awake()
    {
        Instance = this;
    }

    public override void OnNetworkSpawn()
    {
        money.OnValueChanged += (previousValue, newValue) => OnMoneyChanged?.Invoke(this, EventArgs.Empty);
        ammoReserve.OnValueChanged += (previousValue, newValue) => OnAmmoReserveChanged?.Invoke(this, EventArgs.Empty);

        if (IsServer)
        {
            GameManager.Instance.OnDayNightChanged += GameManager_OnDayNightChanged;
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && GameManager.Instance != null)
        {
            GameManager.Instance.OnDayNightChanged -= GameManager_OnDayNightChanged;
        }
    }

    private void GameManager_OnDayNightChanged(object sender, EventArgs e)
    {
        if (GameManager.Instance.IsNight())
        {
            ConvertSurplusToAmmo();
        }
        else
        {
            servedAtDayStart = CustomerManager.Instance.GetCustomersServed();
        }
    }

    //Every finished dish and loose ingredient still in the kitchen is unsold food. Empty plates are not food.
    private void ConvertSurplusToAmmo()
    {
        int surplus = CustomerManager.Instance.TakeAllDishes();
        foreach (KitchenObject kitchenObject in FindObjectsByType<KitchenObject>(FindObjectsSortMode.None))
        {
            //Stoves keep what's on the fire: pulling it out from under them would leave the stove stuck in Frying
            if ((kitchenObject.TryGetPlate(out PlateKitchenObject plate) && plate.GetKitchenObjectSOList().Count == 0)
                || kitchenObject.GetKitchenObjectParent() is StoveCounter)
            {
                continue;
            }
            surplus++;
            KitchenObject.DestroyKitchenObject(kitchenObject);
        }

        int sold = CustomerManager.Instance.GetCustomersServed() - servedAtDayStart;
        int ammo = surplus * ammoPerSurplusFood;
        ammoReserve.Value += ammo;
        foodTrashedLastDay = foodTrashedToday;
        foodTrashedToday = 0;
        SurplusConvertedClientRpc(sold + surplus + foodTrashedLastDay, sold, surplus, foodTrashedLastDay, ammo);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void SurplusConvertedClientRpc(int produced, int sold, int surplus, int trashed, int ammo)
    {
        OnSurplusConverted?.Invoke(this, new OnSurplusConvertedEventArgs
        {
            foodProduced = produced,
            foodSold = sold,
            foodSurplus = surplus,
            foodTrashed = trashed,
            ammoReceived = ammo
        });
    }

    //Server only
    public void RegisterTrashedFood(int count)
    {
        foodTrashedToday += count;
    }

    //Food thrown away during the last finished day
    public int GetFoodTrashedLastDay()
    {
        return foodTrashedLastDay;
    }

    //---------------PUBLIC API-----------------
    //Server only
    public void RegisterFeed(RecipeSO recipeSO, CustomerMood mood, Vector3 position)
    {
        int orderPrice = recipeSO.kitchenObjectSOList.Count * moneyPerIngredient;
        float tip = mood == CustomerMood.Normal ? normalTip : mood == CustomerMood.Faminto ? famintoTip : 0f;
        int amount = Mathf.RoundToInt(orderPrice * (1f + tip));

        earnedByPlate.Value += amount;
        money.Value += amount;
        MoneyEarnedClientRpc(amount, tip > 0f, position);
    }

    [Rpc(SendTo.ClientsAndHost)]
    private void MoneyEarnedClientRpc(int amount, bool hadTip, Vector3 position)
    {
        OnMoneyEarned?.Invoke(this, new OnMoneyEarnedEventArgs
        {
            amount = amount,
            hadTip = hadTip,
            position = position
        });
    }

    //Server only. False (and nothing spent) when the team can't afford it
    public bool TrySpend(int amount)
    {
        if (money.Value < amount)
        {
            return false;
        }
        money.Value -= amount;
        return true;
    }

    //Server only. Takes up to 'wanted' ammo units from the reserve and returns how many it got
    public int TakeAmmo(int wanted)
    {
        int taken = Mathf.Clamp(wanted, 0, ammoReserve.Value);
        ammoReserve.Value -= taken;
        return taken;
    }

    public int GetMoney()
    {
        return money.Value;
    }

    public int GetEarnedByPlate()
    {
        return earnedByPlate.Value;
    }

    public int GetAmmoReserve()
    {
        return ammoReserve.Value;
    }
}
