using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

//Server-authoritative customer simulation (GDD sections 4-7). Customers only exist during the day and never attack:
//at the max stress level (Colapso) they give up and leave. The night belongs to the rats (RatManager).
//The server owns every customer and mirrors a compact snapshot into a NetworkList at a fixed rate;
//clients render those snapshots with CustomerVisual, so no customer prefab needs to be network-registered.
public class CustomerManager : NetworkBehaviour
{
    public const int RAGE_MAX = 120;
    private const int RAGE_FAMINTO = 30;
    private const int RAGE_DESESPERADO = 55;
    private const int RAGE_FURIOSO = 80;
    private const int RAGE_COLAPSO = 100;

    //---------------SINGLETON NETCODE-----------------
    public static CustomerManager Instance { get; private set; }

    //---------------EVENTS-----------------
    public event EventHandler<OnCustomerReactionEventArgs> OnCustomerReaction;
    public class OnCustomerReactionEventArgs : EventArgs
    {
        public ushort customerId;
        public Reaction reaction;
        public Vector3 position;
    }

    //Fired on every client when a customer reaches the counter or its order leaves the queue
    public event EventHandler OnOrderListChanged;

    //Table service: fired on every client when a dish appears at the counter, moves to a tray or is served
    public event EventHandler OnDishesChanged;

    public enum Reaction : byte
    {
        Fed,
        WrongOrder,
        DeliveryFailed,
        LeftAngry
    }

    //---------------FIELDS-----------------
    [Header("Scene")]
    [SerializeField] private List<RecipeSO> recipeSOList;
    [SerializeField] private Transform servicePoint;
    [SerializeField] private Transform[] spawnPoints;
    [Tooltip("Local-only visual, must NOT have a NetworkObject")]
    [SerializeField] private CustomerVisual customerVisualPrefab;

    [Header("Tables")]
    [Tooltip("Seats come from each table's CustomerPoints. Empty = half rings in front of the service point")]
    [SerializeField] private CustomerTable[] tables;
    [Tooltip("How many dishes a waiter can stack")]
    [SerializeField] private int trayCapacity = 3;
    [Tooltip("Where customers without a free seat wait, measured from the service point along its forward")]
    [SerializeField] private float overflowDistance = 2.5f;

    [Header("Dev")]
    [Tooltip("Editor only: use the multiplayer table service (counter -> tray -> table) even in singleplayer")]
    [SerializeField] private bool devForceTableService;

    [Header("Day")]
    [SerializeField] private int maxCustomers = 24;
    [SerializeField] private float calmSpawnInterval = 8f;
    [SerializeField] private float calmStartHungerMax = 15f;

    [Header("Hunger / Anger")]
    [SerializeField] private float hungerPerSecond = 2f;
    [SerializeField] private float wrongOrderAnger = 25f;

    [Header("Movement")]
    [SerializeField] private float walkSpeed = 2.2f;
    [SerializeField] private float desperateSpeedMultiplier = 1.7f;
    [SerializeField] private float slotSpacing = 1.4f;
    [SerializeField] private float handOffReach = 3f;

    //---------------NETWORK VARIABLES-----------------
    private NetworkList<CustomerData> customerNetworkList;
    //Table service dishes, in the order they were cooked (index 0 = oldest). Changes rarely, so the server edits it directly
    private NetworkList<DishData> dishNetworkList;
    private NetworkVariable<int> customersServed = new NetworkVariable<int>(0);
    private NetworkVariable<int> customersLeftAngry = new NetworkVariable<int>(0);

    //---------------PRIVATE VARIABLES-----------------
    private class ServerCustomer
    {
        public ushort id;
        public Vector3 position;
        public CustomerPhase phase;
        public float hunger;
        public float anger;
        public int recipeIndex;
        public int slot = -1;
        public Vector3 exitPosition;
        public ushort orderTicket;

        public float Rage => Mathf.Clamp(hunger + anger, 0f, RAGE_MAX);
    }

    private readonly List<ServerCustomer> serverCustomerList = new List<ServerCustomer>();
    private readonly Dictionary<ushort, CustomerVisual> customerVisualDictionary = new Dictionary<ushort, CustomerVisual>();
    private readonly HashSet<ushort> seenIdSet = new HashSet<ushort>();
    private readonly List<ushort> staleIdList = new List<ushort>();
    private Vector3[] slotPositions;
    private int[] slotTableIndex; //-1 for the half-ring fallback
    private bool[] slotOccupied;
    private readonly List<DishInfo> dishInfoList = new List<DishInfo>();

    public struct DishInfo
    {
        public ushort dishId;
        public RecipeSO recipeSO;
        public DishState state;
        public ulong carrierClientId;
    }
    private ushort nextCustomerId;
    private ushort nextDishId;
    private ushort nextOrderTicket;
    private readonly List<CustomerData> orderDataList = new List<CustomerData>();
    private readonly List<ushort> orderIdList = new List<ushort>();
    private readonly List<ushort> previousOrderIdList = new List<ushort>();
    private readonly List<RecipeSO> orderRecipeSOList = new List<RecipeSO>();
    private float spawnTimer = 2f;
    private float syncTimer;
    private const float SYNC_INTERVAL = 0.1f;
    private RushEconomy rushEconomy;

    //---------------UNITY METHODS-----------------
    private void Awake()
    {
        Instance = this;
        customerNetworkList = new NetworkList<CustomerData>();
        dishNetworkList = new NetworkList<DishData>();
        rushEconomy = GetComponent<RushEconomy>();
    }

    public override void OnNetworkSpawn()
    {
        BuildSlots();
        dishNetworkList.OnListChanged += DishNetworkList_OnListChanged;
        RebuildDishInfoList();

        if (IsServer)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback += NetworkManager_OnClientDisconnectCallback;
            GameManager.Instance.OnDayNightChanged += GameManager_OnDayNightChanged;
        }
    }

    //Dusk closes the restaurant: everyone still around goes home (no penalty, it's closing time)
    private void GameManager_OnDayNightChanged(object sender, EventArgs e)
    {
        if (!GameManager.Instance.IsNight())
        {
            spawnTimer = 2f;
            return;
        }
        foreach (ServerCustomer customer in serverCustomerList)
        {
            if (customer.phase != CustomerPhase.Leaving)
            {
                ReleaseSlot(customer);
                customer.phase = CustomerPhase.Leaving;
            }
        }
    }

    //A waiter who drops out puts their dishes back on the counter
    private void NetworkManager_OnClientDisconnectCallback(ulong clientId)
    {
        for (int i = 0; i < dishNetworkList.Count; i++)
        {
            DishData dishData = dishNetworkList[i];
            if (dishData.State == DishState.OnTray && dishData.carrier == clientId)
            {
                dishData.state = (byte)DishState.AtCounter;
                dishNetworkList[i] = dishData;
            }
        }
    }

    public override void OnNetworkDespawn()
    {
        if (IsServer && NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientDisconnectCallback -= NetworkManager_OnClientDisconnectCallback;
        }
        if (IsServer && GameManager.Instance != null)
        {
            GameManager.Instance.OnDayNightChanged -= GameManager_OnDayNightChanged;
        }
    }

    public override void OnDestroy()
    {
        foreach (CustomerVisual customerVisual in customerVisualDictionary.Values)
        {
            if (customerVisual != null)
            {
                Destroy(customerVisual.gameObject);
            }
        }
        base.OnDestroy();
    }

    private void Update()
    {
        if (IsServer && GameManager.Instance.IsGamePlaying())
        {
            float deltaTime = Time.deltaTime;
            if (!GameManager.Instance.IsNight())
            {
                HandleSpawning(deltaTime);
            }
            SimulateCustomers(deltaTime);

            syncTimer -= deltaTime;
            if (syncTimer <= 0f)
            {
                syncTimer = SYNC_INTERVAL;
                SyncNetworkList();
            }
        }

        UpdateVisuals();
    }

    //---------------SPAWNING-----------------
    private void HandleSpawning(float deltaTime)
    {
        spawnTimer -= deltaTime;
        if (spawnTimer <= 0f)
        {
            spawnTimer = calmSpawnInterval;
            SpawnCustomer(UnityEngine.Random.Range(0f, calmStartHungerMax));
        }
    }

    private void SpawnCustomer(float startHunger)
    {
        if (serverCustomerList.Count >= maxCustomers || spawnPoints.Length == 0 || recipeSOList.Count == 0)
        {
            return;
        }

        Vector2 offset = UnityEngine.Random.insideUnitCircle * 1.5f;
        Vector3 spawnPosition = spawnPoints[UnityEngine.Random.Range(0, spawnPoints.Length)].position + new Vector3(offset.x, 0f, offset.y);
        spawnPosition.y = servicePoint.position.y;

        ServerCustomer customer = new ServerCustomer
        {
            id = nextCustomerId++,
            position = spawnPosition,
            phase = CustomerPhase.WalkingIn,
            hunger = startHunger,
            recipeIndex = UnityEngine.Random.Range(0, recipeSOList.Count),
            exitPosition = spawnPoints[UnityEngine.Random.Range(0, spawnPoints.Length)].position,
        };
        customer.exitPosition.y = servicePoint.position.y;
        customer.slot = ClaimSlot();

        serverCustomerList.Add(customer);
        customerNetworkList.Add(ToData(customer));
    }

    //---------------SIMULATION-----------------
    private void SimulateCustomers(float deltaTime)
    {
        Vector3 servicePosition = servicePoint.position;

        for (int i = serverCustomerList.Count - 1; i >= 0; i--)
        {
            ServerCustomer customer = serverCustomerList[i];

            //Stress only builds while standing at the counter waiting for the order
            if (customer.phase == CustomerPhase.Waiting)
            {
                //Capped so a hot dog to the face still makes a visible difference to long-waiting customers
                customer.hunger = Mathf.Min(RAGE_MAX, customer.hunger + hungerPerSecond * deltaTime);
            }

            if (customer.phase != CustomerPhase.Leaving && GetMood(customer.Rage) == CustomerMood.Colapso)
            {
                LeaveAngry(customer);
            }

            //Standing in the overflow: grab a seat as soon as one frees up
            if (customer.slot < 0 && (customer.phase == CustomerPhase.WalkingIn || customer.phase == CustomerPhase.Waiting))
            {
                customer.slot = ClaimSlot();
            }

            Vector3 target = GetTarget(customer, servicePosition);

            float speed = walkSpeed * (GetMood(customer.Rage) >= CustomerMood.Desesperado ? desperateSpeedMultiplier : 1f);
            customer.position = Vector3.MoveTowards(customer.position, target, speed * deltaTime);
            customer.position.y = servicePosition.y;

            float distanceToTarget = FlatDistance(customer.position, target);
            switch (customer.phase)
            {
                case CustomerPhase.WalkingIn:
                    if (distanceToTarget < 0.2f)
                    {
                        customer.phase = CustomerPhase.Waiting;
                        if (customer.orderTicket == 0 && customer.slot >= 0)
                        {
                            //First time seated: the order is registered in arrival order
                            customer.orderTicket = ++nextOrderTicket;
                        }
                    }
                    break;
                case CustomerPhase.Waiting:
                    if (distanceToTarget > 1f)
                    {
                        //Pushed out of the line by the crowd
                        customer.phase = CustomerPhase.WalkingIn;
                    }
                    break;
                case CustomerPhase.Leaving:
                    if (distanceToTarget < 0.5f)
                    {
                        RemoveCustomerAt(i);
                        continue;
                    }
                    break;
            }
        }

        SeparateCustomers();
    }

    //Max stress: gives up on the order and walks away. The lost sale is the penalty (there is no reputation system)
    private void LeaveAngry(ServerCustomer customer)
    {
        ReleaseSlot(customer);
        customer.phase = CustomerPhase.Leaving;
        customersLeftAngry.Value++;
        ReactionClientRpc(customer.id, Reaction.LeftAngry, customer.position);
    }

    private Vector3 GetTarget(ServerCustomer customer, Vector3 servicePosition)
    {
        if (customer.phase == CustomerPhase.Leaving)
        {
            return customer.exitPosition;
        }
        //Every seat taken: crowd in front of the service point
        return customer.slot >= 0 ? slotPositions[customer.slot] : GetOverflowPosition(servicePosition);
    }

    private Vector3 GetOverflowPosition(Vector3 servicePosition)
    {
        Vector3 outward = servicePoint.forward;
        outward.y = 0f;
        return servicePosition + outward.normalized * overflowDistance;
    }

    private static bool IsSeated(ServerCustomer customer)
    {
        return customer.slot >= 0 && customer.phase == CustomerPhase.Waiting;
    }

    private void SeparateCustomers()
    {
        const float minDistance = 0.9f;

        for (int i = 0; i < serverCustomerList.Count; i++)
        {
            for (int j = i + 1; j < serverCustomerList.Count; j++)
            {
                ServerCustomer a = serverCustomerList[i];
                ServerCustomer b = serverCustomerList[j];
                if (IsSeated(a) && IsSeated(b))
                {
                    //Seats around a table are closer than minDistance; don't push people off their chairs
                    continue;
                }
                Vector3 delta = b.position - a.position;
                delta.y = 0f;
                float distance = delta.magnitude;
                if (distance < minDistance && distance > 0.0001f)
                {
                    Vector3 push = delta / distance * ((minDistance - distance) * 0.5f);
                    a.position -= push;
                    b.position += push;
                }
            }
        }
    }

    private void RemoveCustomerAt(int index)
    {
        ReleaseSlot(serverCustomerList[index]);
        serverCustomerList.RemoveAt(index);
        customerNetworkList.RemoveAt(index);
    }

    private void SyncNetworkList()
    {
        for (int i = 0; i < serverCustomerList.Count; i++)
        {
            CustomerData customerData = ToData(serverCustomerList[i]);
            if (!customerNetworkList[i].Equals(customerData))
            {
                customerNetworkList[i] = customerData;
            }
        }
    }

    private CustomerData ToData(ServerCustomer customer)
    {
        return new CustomerData
        {
            id = customer.id,
            //Rounded so tiny jitter doesn't mark the element dirty every sync
            position = new Vector3(Mathf.Round(customer.position.x * 50f) / 50f, customer.position.y, Mathf.Round(customer.position.z * 50f) / 50f),
            mood = (byte)GetMood(customer.Rage),
            phase = (byte)customer.phase,
            recipeIndex = (byte)customer.recipeIndex,
            rage = (byte)Mathf.RoundToInt(customer.Rage),
            orderTicket = customer.orderTicket,
            slot = customer.slot >= 0 ? (byte)customer.slot : CustomerData.NO_SLOT,
        };
    }

    public static CustomerMood GetMood(float rage)
    {
        if (rage >= RAGE_COLAPSO) return CustomerMood.Colapso;
        if (rage >= RAGE_FURIOSO) return CustomerMood.Furioso;
        if (rage >= RAGE_DESESPERADO) return CustomerMood.Desesperado;
        if (rage >= RAGE_FAMINTO) return CustomerMood.Faminto;
        return CustomerMood.Normal;
    }

    //---------------WAITING SLOTS-----------------
    //Half rings in front of the service point, filled from the inside out
    private void BuildSlots()
    {
        if (tables != null && tables.Length > 0)
        {
            BuildTableSlots();
            return;
        }

        slotPositions = new Vector3[maxCustomers];
        slotTableIndex = new int[maxCustomers];
        slotOccupied = new bool[maxCustomers];
        for (int i = 0; i < maxCustomers; i++)
        {
            slotTableIndex[i] = -1;
        }

        Vector3 outward = servicePoint.forward;
        outward.y = 0f;
        outward.Normalize();

        int slotIndex = 0;
        for (int ring = 0; slotIndex < maxCustomers; ring++)
        {
            float radius = 2f + ring * slotSpacing;
            int ringCapacity = Mathf.Max(3, Mathf.FloorToInt(Mathf.PI * radius * (160f / 180f) / slotSpacing));
            for (int k = 0; k < ringCapacity && slotIndex < maxCustomers; k++)
            {
                float angle = Mathf.Lerp(-80f, 80f, ringCapacity == 1 ? 0.5f : k / (float)(ringCapacity - 1));
                slotPositions[slotIndex++] = servicePoint.position + Quaternion.Euler(0f, angle, 0f) * outward * radius;
            }
        }
    }

    //One seat per CustomerPoint, in table order (table 1 seats first)
    private void BuildTableSlots()
    {
        List<Vector3> positionList = new List<Vector3>();
        List<int> tableIndexList = new List<int>();
        for (int t = 0; t < tables.Length; t++)
        {
            foreach (Transform customerPoint in tables[t].GetCustomerPoints())
            {
                Vector3 seatPosition = customerPoint.position;
                seatPosition.y = servicePoint.position.y;
                positionList.Add(seatPosition);
                tableIndexList.Add(t);
            }
        }

        //CustomerData.slot is a byte and NO_SLOT is reserved
        int seatCount = Mathf.Min(positionList.Count, CustomerData.NO_SLOT);
        slotPositions = positionList.GetRange(0, seatCount).ToArray();
        slotTableIndex = tableIndexList.GetRange(0, seatCount).ToArray();
        slotOccupied = new bool[seatCount];
    }

    private int ClaimSlot()
    {
        for (int i = 0; i < slotOccupied.Length; i++)
        {
            if (!slotOccupied[i])
            {
                slotOccupied[i] = true;
                return i;
            }
        }
        return -1;
    }

    private void ReleaseSlot(ServerCustomer customer)
    {
        if (customer.slot >= 0)
        {
            slotOccupied[customer.slot] = false;
            customer.slot = -1;
        }
    }

    //---------------FEEDING (GDD: Alimentar)-----------------
    //handOff = player gives the plate straight to the nearest customer; otherwise it goes through the DeliveryCounter
    public void DeliverPlate(PlateKitchenObject plateKitchenObject, Player player, bool handOff)
    {
        DeliverPlateServerRpc(new NetworkObjectReference(plateKitchenObject.NetworkObject), new NetworkObjectReference(player.NetworkObject), handOff);
    }

    [Rpc(SendTo.Server)]
    private void DeliverPlateServerRpc(NetworkObjectReference plateReference, NetworkObjectReference playerReference, bool handOff, RpcParams rpcParams = default)
    {
        if (!plateReference.TryGet(out NetworkObject plateNetworkObject) || !playerReference.TryGet(out NetworkObject playerNetworkObject))
        {
            //Plate already delivered/destroyed
            return;
        }

        PlateKitchenObject plateKitchenObject = plateNetworkObject.GetComponent<PlateKitchenObject>();
        Player player = playerNetworkObject.GetComponent<Player>();
        if (plateKitchenObject == null || player == null || player.OwnerClientId != rpcParams.Receive.SenderClientId || player.GetKitchenObject() != plateKitchenObject)
        {
            return;
        }

        int recipeIndex = FindRecipeIndex(plateKitchenObject.GetKitchenObjectSOList());

        if (handOff)
        {
            ServerCustomer customer = FindNearestCustomer(player.transform.position, handOffReach);
            if (customer == null)
            {
                //Nobody to hand it to, the player keeps the plate
                return;
            }

            if (customer.recipeIndex == recipeIndex)
            {
                FeedCustomer(customer);
            }
            else
            {
                customer.anger = Mathf.Min(RAGE_MAX, customer.anger + wrongOrderAnger);
                ReactionClientRpc(customer.id, Reaction.WrongOrder, customer.position);
            }
        }
        else if (IsTableServiceMode())
        {
            //Table service: any valid recipe goes on the counter as a free dish; the waiters decide where it goes
            if (recipeIndex >= 0)
            {
                dishNetworkList.Add(new DishData
                {
                    id = nextDishId++,
                    recipeIndex = (byte)recipeIndex,
                    state = (byte)DishState.AtCounter,
                });
            }
            else
            {
                ReactionClientRpc(ushort.MaxValue, Reaction.DeliveryFailed, servicePoint.position);
            }
        }
        else
        {
            //GDD "Servir": the counter serves whoever is closest to snapping first
            ServerCustomer bestCustomer = null;
            foreach (ServerCustomer customer in serverCustomerList)
            {
                if (customer.phase != CustomerPhase.Leaving && customer.recipeIndex == recipeIndex
                    && (bestCustomer == null || customer.Rage > bestCustomer.Rage))
                {
                    bestCustomer = customer;
                }
            }

            if (bestCustomer != null)
            {
                FeedCustomer(bestCustomer);
            }
            else
            {
                ReactionClientRpc(ushort.MaxValue, Reaction.DeliveryFailed, servicePoint.position);
            }
        }

        KitchenObject.DestroyKitchenObject(plateKitchenObject);
    }

    private void FeedCustomer(ServerCustomer customer)
    {
        //Paid before resetting: the tip depends on how patient the customer still was
        rushEconomy.RegisterFeed(recipeSOList[customer.recipeIndex], GetMood(customer.Rage), customer.position);

        ReleaseSlot(customer);
        customer.phase = CustomerPhase.Leaving;
        customer.hunger = 0f;
        customer.anger = 0f;
        customersServed.Value++;
        ReactionClientRpc(customer.id, Reaction.Fed, customer.position);
    }

    //---------------TABLE SERVICE (multiplayer)-----------------
    //Single player keeps the direct counter delivery; the dev toggle forces this flow without a second instance
    public bool IsTableServiceMode()
    {
        if (tables == null || tables.Length == 0)
        {
            return false;
        }
#if UNITY_EDITOR
        if (devForceTableService)
        {
            return true;
        }
#endif
        return GameManagerMultiplayer.playMultiplayer;
    }

    //Waiter takes the oldest dish from the counter onto their tray
    public void PickUpDish(Player player)
    {
        PickUpDishServerRpc(new NetworkObjectReference(player.NetworkObject));
    }

    [Rpc(SendTo.Server)]
    private void PickUpDishServerRpc(NetworkObjectReference playerReference, RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        if (!playerReference.TryGet(out NetworkObject playerNetworkObject)) return;
        Player player = playerNetworkObject.GetComponent<Player>();
        if (player == null || player.OwnerClientId != clientId || player.HasKitchenObject()) return;
        if (GetTrayCount(clientId) >= trayCapacity) return;

        //The list is in cooking order, so the first one at the counter is the oldest
        for (int i = 0; i < dishNetworkList.Count; i++)
        {
            DishData dishData = dishNetworkList[i];
            if (dishData.State == DishState.AtCounter)
            {
                dishData.state = (byte)DishState.OnTray;
                dishData.carrier = clientId;
                dishNetworkList[i] = dishData;
                return;
            }
        }
    }

    //Waiter with dishes nobody wants: the whole tray goes in the trash (and counts as trashed food)
    public void TrashTrayDishes()
    {
        TrashTrayDishesServerRpc();
    }

    [Rpc(SendTo.Server)]
    private void TrashTrayDishesServerRpc(RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        int trashed = 0;
        //Backwards because trashed dishes are removed from the list
        for (int i = dishNetworkList.Count - 1; i >= 0; i--)
        {
            if (dishNetworkList[i].State == DishState.OnTray && dishNetworkList[i].carrier == clientId)
            {
                dishNetworkList.RemoveAt(i);
                trashed++;
            }
        }
        rushEconomy.RegisterTrashedFood(trashed);
    }

    //Serves every dish on the player's tray that someone seated at this table ordered.
    //Dishes nobody here wants stay on the tray for another table
    public void ServeTable(CustomerTable table, Player player)
    {
        int tableIndex = Array.IndexOf(tables, table);
        if (tableIndex < 0)
        {
            Debug.LogWarning($"{table.name} is not in CustomerManager's tables list");
            return;
        }
        ServeTableServerRpc(tableIndex, new NetworkObjectReference(player.NetworkObject));
    }

    [Rpc(SendTo.Server)]
    private void ServeTableServerRpc(int tableIndex, NetworkObjectReference playerReference, RpcParams rpcParams = default)
    {
        ulong clientId = rpcParams.Receive.SenderClientId;
        if (!playerReference.TryGet(out NetworkObject playerNetworkObject)) return;
        Player player = playerNetworkObject.GetComponent<Player>();
        if (player == null || player.OwnerClientId != clientId) return;

        //Backwards because served dishes are removed from the list
        for (int i = dishNetworkList.Count - 1; i >= 0; i--)
        {
            DishData dishData = dishNetworkList[i];
            if (dishData.State != DishState.OnTray || dishData.carrier != clientId)
            {
                continue;
            }

            ServerCustomer customer = FindCustomerAtTable(tableIndex, dishData.recipeIndex);
            if (customer != null)
            {
                //FeedCustomer sets them to Leaving, so the next dish can't pick the same customer
                FeedCustomer(customer);
                dishNetworkList.RemoveAt(i);
            }
        }
    }

    //Who at this table receives a dish of this recipe (null = nobody here ordered it)
    private ServerCustomer FindCustomerAtTable(int tableIndex, int recipeIndex)
    {
        //The angriest one gets it first: they're the closest to giving up and leaving
        ServerCustomer angriestCustomer = null;
        foreach (ServerCustomer customer in serverCustomerList)
        {
            if (!IsSeated(customer) || slotTableIndex[customer.slot] != tableIndex || customer.recipeIndex != recipeIndex)
            {
                continue;
            }

            if (angriestCustomer == null || customer.Rage > angriestCustomer.Rage)
            {
                angriestCustomer = customer;
            }
        }
        return angriestCustomer;
    }

    private int GetTrayCount(ulong clientId)
    {
        int count = 0;
        foreach (DishData dishData in dishNetworkList)
        {
            if (dishData.State == DishState.OnTray && dishData.carrier == clientId)
            {
                count++;
            }
        }
        return count;
    }

    private int FindRecipeIndex(List<KitchenObjectSO> plateKitchenObjectSOList)
    {
        for (int i = 0; i < recipeSOList.Count; i++)
        {
            List<KitchenObjectSO> recipeKitchenObjectSOList = recipeSOList[i].kitchenObjectSOList;
            if (recipeKitchenObjectSOList.Count != plateKitchenObjectSOList.Count)
            {
                continue;
            }

            bool plateContentsMatchesRecipe = true;
            foreach (KitchenObjectSO recipeKitchenObjectSO in recipeKitchenObjectSOList)
            {
                if (!plateKitchenObjectSOList.Contains(recipeKitchenObjectSO))
                {
                    plateContentsMatchesRecipe = false;
                    break;
                }
            }

            if (plateContentsMatchesRecipe)
            {
                return i;
            }
        }
        return -1;
    }

    private ServerCustomer FindNearestCustomer(Vector3 position, float reach)
    {
        ServerCustomer nearestCustomer = null;
        float nearestDistance = reach;
        foreach (ServerCustomer customer in serverCustomerList)
        {
            float distance = FlatDistance(customer.position, position);
            if (customer.phase != CustomerPhase.Leaving && distance < nearestDistance)
            {
                nearestCustomer = customer;
                nearestDistance = distance;
            }
        }
        return nearestCustomer;
    }

    //Client-side check (replicated data) so pressing Interact in empty space doesn't send the plate away
    public bool HasCustomerInReach(Vector3 position)
    {
        foreach (CustomerData customerData in customerNetworkList)
        {
            if (customerData.Phase != CustomerPhase.Leaving && FlatDistance(customerData.position, position) < handOffReach)
            {
                return true;
            }
        }
        return false;
    }

    //---------------CLIENT RPCS-----------------
    [Rpc(SendTo.ClientsAndHost)]
    private void ReactionClientRpc(ushort customerId, Reaction reaction, Vector3 position)
    {
        if (customerVisualDictionary.TryGetValue(customerId, out CustomerVisual customerVisual))
        {
            customerVisual.PlayReaction(reaction);
        }

        OnCustomerReaction?.Invoke(this, new OnCustomerReactionEventArgs
        {
            customerId = customerId,
            reaction = reaction,
            position = position
        });
    }

    //---------------VISUALS (every client)-----------------
    private void UpdateVisuals()
    {
        if (!IsSpawned)
        {
            return;
        }

        seenIdSet.Clear();
        foreach (CustomerData customerData in customerNetworkList)
        {
            seenIdSet.Add(customerData.id);
            if (!customerVisualDictionary.TryGetValue(customerData.id, out CustomerVisual customerVisual))
            {
                customerVisual = Instantiate(customerVisualPrefab, customerData.position, Quaternion.identity);
                customerVisualDictionary.Add(customerData.id, customerVisual);
            }
            customerVisual.SetData(customerData, GetRecipeSO(customerData.recipeIndex), GetSeatLookTarget(customerData));
        }

        UpdateOrderList();

        staleIdList.Clear();
        foreach (ushort id in customerVisualDictionary.Keys)
        {
            if (!seenIdSet.Contains(id))
            {
                staleIdList.Add(id);
            }
        }
        foreach (ushort id in staleIdList)
        {
            Destroy(customerVisualDictionary[id].gameObject);
            customerVisualDictionary.Remove(id);
        }
    }

    //---------------ORDER QUEUE (every client)-----------------
    //Rebuilt from the replicated snapshot; the event only fires when the queue actually changes,
    //so DeliveryManagerUI doesn't recreate its templates every frame
    private void UpdateOrderList()
    {
        orderDataList.Clear();
        foreach (CustomerData customerData in customerNetworkList)
        {
            if (HasOpenOrder(customerData))
            {
                orderDataList.Add(customerData);
            }
        }
        orderDataList.Sort((a, b) => a.orderTicket.CompareTo(b.orderTicket));

        orderIdList.Clear();
        foreach (CustomerData customerData in orderDataList)
        {
            orderIdList.Add(customerData.id);
        }

        if (!IsSameIdList(orderIdList, previousOrderIdList))
        {
            previousOrderIdList.Clear();
            previousOrderIdList.AddRange(orderIdList);

            orderRecipeSOList.Clear();
            foreach (CustomerData customerData in orderDataList)
            {
                orderRecipeSOList.Add(GetRecipeSO(customerData.recipeIndex));
            }
            OnOrderListChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool HasOpenOrder(CustomerData customerData)
    {
        if (customerData.orderTicket == 0 && customerData.Phase != CustomerPhase.Waiting)
        {
            return false;
        }
        return true;
    }

    //Seated customers face the center of their table
    private Vector3? GetSeatLookTarget(CustomerData customerData)
    {
        if (customerData.Phase != CustomerPhase.Waiting || customerData.slot == CustomerData.NO_SLOT
            || slotTableIndex == null || customerData.slot >= slotTableIndex.Length)
        {
            return null;
        }
        int tableIndex = slotTableIndex[customerData.slot];
        return tableIndex >= 0 ? tables[tableIndex].GetCenter() : (Vector3?)null;
    }

    //Dishes only change on cook / pick up / serve / disconnect, so the NetworkList event is enough (no per-frame diff)
    private void DishNetworkList_OnListChanged(NetworkListEvent<DishData> changeEvent)
    {
        RebuildDishInfoList();
        OnDishesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildDishInfoList()
    {
        dishInfoList.Clear();
        foreach (DishData dishData in dishNetworkList)
        {
            dishInfoList.Add(new DishInfo
            {
                dishId = dishData.id,
                recipeSO = GetRecipeSO(dishData.recipeIndex),
                state = dishData.State,
                carrierClientId = dishData.carrier,
            });
        }
    }

    private static bool IsSameIdList(List<ushort> a, List<ushort> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    //---------------PUBLIC API-----------------
    public RecipeSO GetRecipeSO(int recipeIndex)
    {
        return recipeIndex < recipeSOList.Count ? recipeSOList[recipeIndex] : null;
    }

    //Recipes of the customers who already reached the counter, in arrival order
    public List<RecipeSO> GetOrderRecipeSOList()
    {
        return orderRecipeSOList;
    }

    //Dishes waiting on the DeliveryCounter, oldest first
    public void GetCounterDishes(List<DishInfo> resultList)
    {
        resultList.Clear();
        foreach (DishInfo dishInfo in dishInfoList)
        {
            if (dishInfo.state == DishState.AtCounter) resultList.Add(dishInfo);
        }
    }

    //Dishes stacked on this player's tray, oldest first
    public void GetTrayDishes(ulong clientId, List<DishInfo> resultList)
    {
        resultList.Clear();
        foreach (DishInfo dishInfo in dishInfoList)
        {
            if (dishInfo.state == DishState.OnTray && dishInfo.carrierClientId == clientId) resultList.Add(dishInfo);
        }
    }

    public bool IsCarryingDishes(ulong clientId)
    {
        foreach (DishInfo dishInfo in dishInfoList)
        {
            if (dishInfo.state == DishState.OnTray && dishInfo.carrierClientId == clientId) return true;
        }
        return false;
    }

    public int GetCustomersServed()
    {
        return customersServed.Value;
    }

    public int GetCustomersLeftAngry()
    {
        return customersLeftAngry.Value;
    }

    //Server only: unsold table-service dishes (counter + trays) are taken away at dusk. Returns how many there were
    public int TakeAllDishes()
    {
        int count = dishNetworkList.Count;
        dishNetworkList.Clear();
        return count;
    }

    public int GetCustomerCount()
    {
        return customerNetworkList.Count;
    }

    public int GetFuriousCustomerCount()
    {
        int furiousCount = 0;
        foreach (CustomerData customerData in customerNetworkList)
        {
            if (customerData.Mood >= CustomerMood.Furioso)
            {
                furiousCount++;
            }
        }
        return furiousCount;
    }

    private static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }
}
